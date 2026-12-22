using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Time;
using SCalenderPlus.Core.Users;

namespace SCalenderPlus.Application.Bookings;

/// <param name="Locale"><c>en</c> or <c>de</c>, for mails.</param>
/// <param name="TimeZone">The zone the guest sees; default the page's.</param>
/// <param name="ClientIp">The guest's network address, stored against spam.</param>
public sealed record NewBooking(Instant Start, string Name, IReadOnlyDictionary<string, JsonElement> Answers, string? Locale = null, string? TimeZone = null, string? ClientIp = null);

/// <summary>An appointment at its current time (<see cref="Start"/> follows the event when the host moves it).</summary>
public sealed record BookingView(Booking Booking, BookingPage Page, Instant Start, Instant End, bool Cancelled);

/// <summary>A new appointment with the guest's link (its token is only stored hashed).</summary>
public sealed record CreatedBooking(BookingView View, string Token, Uri Link);

/// <summary>
/// Appointments (docs/architecture/booking.md): free slots and booking for anonymous guests, viewing and cancelling
/// with the token of the guest's link, and the managers' list. Guests learn free times, never why others are taken.
/// Booking re-checks the slot under locks on every calendar involved, so a slot cannot be booked twice.
/// </summary>
public sealed class BookingService(
    IAppDbContext db,
    BookingPageService pages,
    EventQueryService events,
    EventWriter writer,
    IUserDirectory users,
    BookingEmails emails,
    IEmailOutbox outbox,
    IOptions<EmailOptions> emailOptions,
    IOptions<BookingPrivacyOptions> privacy,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>Longest range of one slot query (six weeks: a month view).</summary>
    public const int MaxSlotDays = 42;

    /// <summary>An active page; <c>404</c> otherwise, also while its calendar is frozen or its creator or the calendar's owner is suspended.</summary>
    public async Task<BookingPage> PublicPageAsync(string slug, CancellationToken cancellationToken = default) =>
        (await ActiveAsync(slug, cancellationToken).ConfigureAwait(false)).Page;

    /// <summary>The free slots starting on <paramref name="from"/> … <paramref name="to"/> (inclusive, in the page's zone).</summary>
    public async Task<(BookingPage Page, IReadOnlyList<BookingSlot> Slots)> SlotsAsync(string slug, LocalDate from, LocalDate to, CancellationToken cancellationToken = default)
    {
        if (to < from || Period.DaysBetween(from, to) >= MaxSlotDays)
        {
            throw Validation.Failed("to", $"Use a range of 1 to {MaxSlotDays} days.");
        }

        var (page, _) = await ActiveAsync(slug, cancellationToken).ConfigureAwait(false);
        return (page, await FreeAsync(page, from, to, cancellationToken).ConfigureAwait(false));
    }

    public async Task<CreatedBooking> BookAsync(string slug, NewBooking request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (page, calendar) = await ActiveAsync(slug, cancellationToken).ConfigureAwait(false);

        var (answers, errors) = BookingFormValidator.Validate(page.Form, request.Answers, page.DefaultCountry);
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > Booking.NameMaxLength || name.Any(char.IsControl))
        {
            errors = new Dictionary<string, string>(errors, StringComparer.Ordinal) { ["name"] = $"The name must have 1 to {Booking.NameMaxLength} characters." };
        }

        if (errors.Count > 0)
        {
            throw BookingErrors.Invalid(errors);
        }

        var clientIp = privacy.Value.IpDays > 0 ? request.ClientIp : null;
        var yesterday = clock.Now() - Duration.FromHours(24);
        if (clientIp is not null
            && await db.Bookings.CountAsync(b => b.ClientIp == clientIp && b.CreatedAt > yesterday, cancellationToken).ConfigureAwait(false) >= privacy.Value.MaxPerIpPerDay)
        {
            throw BookingErrors.TooManyBookings();
        }

        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return await db.InTransactionAsync(async ct =>
        {
            // Always in the same order, so two pages that block each other's calendars cannot deadlock.
            var involved = await db.BookingBusyCalendars.AsNoTracking().Where(b => b.PageId == page.Id).Select(b => b.CalendarId).ToListAsync(ct).ConfigureAwait(false);
            foreach (var id in involved.Append(page.CalendarId).Order())
            {
                await db.LockAsync(id, ct).ConfigureAwait(false);
            }

            var day = request.Start.InZone(zone).Date;
            var slot = (await FreeAsync(page, day, day, ct).ConfigureAwait(false)).FirstOrDefault(s => s.Start == request.Start);
            if (slot == default)
            {
                throw BookingErrors.SlotTaken();
            }

            var now = clock.Now();
            var ev = NewEvent(page, zone, slot, name, answers, now);
            var booking = new Booking
            {
                Id = Guid.CreateVersion7(),
                PageId = page.Id,
                EventId = ev.Id,
                StartUtc = slot.Start,
                EndUtc = slot.End,
                BufferBeforeMinutes = page.BufferBeforeMinutes,
                BufferAfterMinutes = page.BufferAfterMinutes,
                Name = name,
                Email = answers.Items.FirstOrDefault(a => a.Type == BookingFieldType.Email)?.Text,
                Answers = answers,
                Locale = UserPreferences.SupportedLocales.Contains(request.Locale, StringComparer.Ordinal) ? request.Locale! : page.Language,
                TimeZone = TimeZoneIds.IsValid(request.TimeZone) && request.TimeZone!.Length <= BookingPage.TimeZoneMaxLength ? request.TimeZone : page.TimeZone,
                TokenHash = HashToken(token),
                ClientIp = clientIp,
                CreatedAt = now,
            };
            booking.Customer = booking.Email is not null && await BookingGuestData.OfGuest(db, page.CalendarId, booking.Email).AnyAsync(b => b.Customer, ct).ConfigureAwait(false);
            writer.Add(ev);
            db.Bookings.Add(booking);
            audit.Record(BookingAuditActions.Booked, BookingAuditActions.BookingResourceType, booking.Id.ToString(), null, State(booking), await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
            if (booking.Email is not null && emailOptions.Value.Enabled)
            {
                outbox.Queue(emails.Confirmation(page, booking, token));
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new CreatedBooking(new BookingView(booking, page, slot.Start, slot.End, false), token, emails.AppointmentLink(token));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The guest's appointment; works for inactive pages too.</summary>
    public async Task<BookingView> LookupAsync(string token, CancellationToken cancellationToken = default)
    {
        var (booking, page) = await ByTokenAsync(token, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return (await ViewsAsync([booking], page, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Cancels the guest's appointment until it starts; cancelling again changes nothing.</summary>
    public Task<BookingView> CancelByGuestAsync(string token, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            var (booking, page) = await ByTokenAsync(token, forUpdate: true, ct).ConfigureAwait(false);
            return await CancelAsync(booking, page, BookingCancelledBy.Guest, ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Cancels an appointment as a manager of the page's calendar.</summary>
    public Task<BookingView> CancelByHostAsync(Guid actorId, Guid pageId, Guid bookingId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var (page, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, ct).ConfigureAwait(false);
            var booking = await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId && b.PageId == pageId, ct).ConfigureAwait(false)
                ?? throw BookingErrors.BookingNotFound();
            return await CancelAsync(booking, page, BookingCancelledBy.Host, ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>The page's appointments with the answers, newest first (managers).</summary>
    public async Task<Page<BookingView>> ListAsync(Guid actorId, Guid pageId, PageRequest request, CancellationToken cancellationToken = default)
    {
        var (page, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        var query = db.Bookings.AsNoTracking().Where(b => b.PageId == pageId);
        if (request.After is { } after)
        {
            query = query.Where(b => b.Id < after);
        }

        var rows = await query.OrderByDescending(b => b.Id).Take(request.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return request.ToPage(await ViewsAsync(rows, page, cancellationToken).ConfigureAwait(false), v => v.Booking.Id);
    }

    private async Task<(BookingPage Page, Calendar Calendar)> ActiveAsync(string slug, CancellationToken cancellationToken)
    {
        var found = await db.BookingPages.AsNoTracking().Where(p => p.Slug == slug && p.Active)
            .Join(db.Calendars.AsNoTracking().Where(c => c.FrozenAt == null), p => p.CalendarId, c => c.Id, (p, c) => new { Page = p, Calendar = c })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw BookingErrors.PageNotFound();
        Guid[] responsible = found.Calendar.OwnerUserId is { } owner ? [found.Page.CreatedBy, owner] : [found.Page.CreatedBy];
        if (await users.AnySuspendedAsync(responsible, cancellationToken).ConfigureAwait(false))
        {
            throw BookingErrors.PageNotFound();
        }

        return (found.Page, found.Calendar);
    }

    private async Task<(Booking Booking, BookingPage Page)> ByTokenAsync(string token, bool forUpdate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        var hash = HashToken(token.Trim());
        var bookings = forUpdate ? db.Bookings : db.Bookings.AsNoTracking();
        var booking = await bookings.SingleOrDefaultAsync(b => b.TokenHash == hash, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.TokenInvalid();
        return (booking, await db.BookingPages.AsNoTracking().SingleAsync(p => p.Id == booking.PageId, cancellationToken).ConfigureAwait(false));
    }

    private async Task<BookingView> CancelAsync(Booking booking, BookingPage page, BookingCancelledBy by, CancellationToken cancellationToken)
    {
        var ev = booking.EventId is { } eventId
            ? (await events.ForLifecycleAsync([eventId], cancellationToken: cancellationToken).ConfigureAwait(false)).SingleOrDefault()
            : null;
        var view = View(booking, page, ev);
        if (view.Cancelled)
        {
            return view;
        }

        var now = clock.Now();
        if (view.Start <= now)
        {
            throw BookingErrors.AlreadyStarted();
        }

        ev!.DeletedAt = ev.UpdatedAt = now;
        await writer.ChangedAsync(ev, cancellationToken).ConfigureAwait(false);
        (booking.StartUtc, booking.EndUtc) = (view.Start, view.End);
        booking.CancelledAt = now;
        booking.CancelledBy = by;
        var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, cancellationToken).ConfigureAwait(false);
        audit.Record(BookingAuditActions.Cancelled, BookingAuditActions.BookingResourceType, booking.Id.ToString(), State(booking), new { By = by.ToString().ToLowerInvariant() }, await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false));
        if (booking.Email is not null && emailOptions.Value.Enabled)
        {
            outbox.Queue(emails.Cancellation(page, booking));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw EventErrors.Changed();
        }

        return view with { Cancelled = true };
    }

    private async Task<IReadOnlyList<BookingView>> ViewsAsync(IReadOnlyList<Booking> bookings, BookingPage page, CancellationToken cancellationToken)
    {
        var ids = bookings.Where(b => b.EventId is not null).Select(b => b.EventId!.Value).ToList();
        var byId = (await events.ForLifecycleAsync(ids, cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);
        return [.. bookings.Select(b => View(b, page, b.EventId is { } id ? byId.GetValueOrDefault(id) : null))];
    }

    private static BookingView View(Booking booking, BookingPage page, Event? ev)
    {
        var cancelled = booking.CancelledAt is not null || ev is null or { IsDeleted: true } or { Status: EventStatus.Cancelled };
        return ev is null or { IsDeleted: true } or { AllDay: true }
            ? new BookingView(booking, page, booking.StartUtc, booking.EndUtc, cancelled)
            : new BookingView(booking, page, ev.StartUtc, ev.EndUtc, cancelled);
    }

    /// <summary>
    /// Free slots against the target calendar (all its events, whoever may see them) and the additional calendars
    /// (what their adder sees). More events than a window query returns: nothing is offered rather than a taken slot.
    /// </summary>
    private async Task<IReadOnlyList<BookingSlot>> FreeAsync(BookingPage page, LocalDate from, LocalDate to, CancellationToken cancellationToken)
    {
        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        var now = clock.Now();
        var today = now.InZone(zone).Date;
        from = LocalDate.Max(from, today);
        to = LocalDate.Min(to, today.PlusDays(page.MaxDaysAhead));
        if (to < from)
        {
            return [];
        }

        // A day more on both sides covers every buffer (at most 24 h).
        var start = zone.AtStartOfDay(from.PlusDays(-1)).ToInstant();
        var end = zone.AtStartOfDay(to.PlusDays(2)).ToInstant();
        if (await events.BusyAsync(page.CalendarId, start, end, zone, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return [];
        }

        var taken = found.ToList();
        var others = await db.BookingBusyCalendars.AsNoTracking().Where(b => b.PageId == page.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var adder in others.GroupBy(b => b.AddedBy))
        {
            if (await events.BusyAsync(adder.Key, [.. adder.Select(b => b.CalendarId)], start, end, zone, cancellationToken).ConfigureAwait(false) is not { } more)
            {
                return [];
            }

            taken.AddRange(more);
        }

        var ids = taken.Select(t => t.EventId).Distinct().ToList();
        var bookings = (await db.Bookings.AsNoTracking().Where(b => b.EventId != null && ids.Contains(b.EventId.Value))
            .Select(b => new { EventId = b.EventId!.Value, b.PageId, b.BufferBeforeMinutes, b.BufferAfterMinutes })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(b => b.EventId);

        var busy = new List<BusyTime>(taken.Count);
        foreach (var (eventId, times) in taken)
        {
            if (times.AllDay)
            {
                if (page.AllDayEventsBlock)
                {
                    busy.Add(new BusyTime(zone.AtStartOfDay(times.StartDate!.Value).ToInstant(), zone.AtStartOfDay(times.EndDate!.Value).ToInstant()));
                }
            }
            else if (bookings.TryGetValue(eventId, out var booked))
            {
                busy.Add(new BusyTime(
                    times.StartUtc,
                    times.EndUtc,
                    Duration.FromMinutes(booked.BufferBeforeMinutes),
                    Duration.FromMinutes(booked.BufferAfterMinutes),
                    booked.PageId == page.Id ? times.StartUtc.InZone(zone).Date : null));
            }
            else
            {
                busy.Add(new BusyTime(times.StartUtc, times.EndUtc));
            }
        }

        return BookingSlots.Free(page, zone, from, to, now, busy);
    }

    private static Event NewEvent(BookingPage page, DateTimeZone zone, BookingSlot slot, string name, BookingAnswers answers, Instant now)
    {
        var ev = new Event
        {
            Id = Guid.CreateVersion7(),
            CalendarId = page.CalendarId,
            Title = BookingEvents.Title(page, name),
            Location = page.Location,
            Description = page.DetailsInEvent ? BookingEvents.Description(answers) : null,
            CreatedAt = now,
            UpdatedAt = now,
        };
        ev.Uid = Event.NativeUid(ev.Id);

        // The wall clock of the repeated hour in autumn means its first pass: keep the second one in UTC.
        var times = EventTimes.Timed(slot.Start.InZone(zone).LocalDateTime, slot.End.InZone(zone).LocalDateTime, zone);
        ev.SetTimes(times is not null && times.StartUtc == slot.Start && times.EndUtc == slot.End
            ? times
            : EventTimes.Timed(slot.Start.InUtc().LocalDateTime, slot.End.InUtc().LocalDateTime, DateTimeZone.Utc)!);
        return ev;
    }

    private static object State(Booking booking) => new
    {
        booking.PageId,
        booking.EventId,
        Start = booking.StartUtc.ToDateTimeOffset(),
        End = booking.EndUtc.ToDateTimeOffset(),
    };

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
