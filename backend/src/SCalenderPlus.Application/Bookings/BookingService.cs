using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Branding;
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

/// <param name="Files">The files of the answers that still exist (managers' list only).</param>
/// <summary>An appointment at its current time (<see cref="Start"/> follows the event when the host moves it).</summary>
public sealed record BookingView(Booking Booking, BookingPage Page, Instant Start, Instant End, bool Cancelled, RemoteState? Remote = null, IReadOnlySet<Guid>? Files = null);

/// <summary>What is known about an appointment that is stored only in a remote calendar.</summary>
public enum RemoteState
{
    /// <summary>As the remote calendar has it now.</summary>
    Current,

    /// <summary>As it was booked; the remote calendar was not asked or did not answer.</summary>
    AsBooked,

    /// <summary>As it was booked; we have no access to the remote calendar any more.</summary>
    Disconnected,
}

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
    RemoteBookings remote,
    BookingFiles files,
    EventQueryService events,
    EventWriter writer,
    IUserDirectory users,
    RegistrationSeats seats,
    BookingEmails emails,
    PageBranding branding,
    IEmailOutbox outbox,
    IOptions<EmailOptions> emailOptions,
    IOptions<BookingPrivacyOptions> privacy,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>Longest range of one slot query (six weeks: a month view).</summary>
    public const int MaxSlotDays = 42;

    /// <summary>An active page; <c>404</c> otherwise, also after a takedown and while its calendar is frozen or its creator or the calendar's owner is suspended.</summary>
    public async Task<BookingPage> PublicPageAsync(string slug, CancellationToken cancellationToken = default) =>
        (await ActiveAsync(slug, cancellationToken).ConfigureAwait(false)).Page;

    /// <summary>Stores a guest's file until the booking that names its token.</summary>
    public async Task<UploadedBookingFile> UploadAsync(string slug, string? field, string? name, byte[] content, CancellationToken cancellationToken = default) =>
        await files.UploadAsync(await PublicPageAsync(slug, cancellationToken).ConfigureAwait(false), field, name, content, cancellationToken).ConfigureAwait(false);

    /// <summary>A file of an appointment (managers).</summary>
    public async Task<BookingFileContent> FileAsync(Guid actorId, Guid pageId, Guid bookingId, Guid fileId, CancellationToken cancellationToken = default)
    {
        await pages.LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return await files.DownloadAsync(pageId, bookingId, fileId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The free slots starting on <paramref name="from"/> … <paramref name="to"/> (inclusive, in the page's zone).</summary>
    public async Task<(BookingPage Page, IReadOnlyList<BookingSlot> Slots)> SlotsAsync(string slug, LocalDate from, LocalDate to, CancellationToken cancellationToken = default)
    {
        if (to < from || Period.DaysBetween(from, to) >= MaxSlotDays)
        {
            throw Validation.Failed("to", $"Use a range of 1 to {MaxSlotDays} days.");
        }

        var (page, _) = await ActiveAsync(slug, cancellationToken).ConfigureAwait(false);
        if (page.Kind != BookingPageKind.Appointment)
        {
            return (page, []);
        }

        var snapshot = page.RemoteOnly && Window(page, from, to) is { } window
            ? await remote.SnapshotAsync(page, window.Start, window.End, cancellationToken).ConfigureAwait(false)
            : null;
        return (page, await FreeAsync(page, from, to, snapshot, cancellationToken).ConfigureAwait(false));
    }

    public async Task<CreatedBooking> BookAsync(string slug, NewBooking request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (page, calendar) = await ActiveAsync(slug, cancellationToken).ConfigureAwait(false);
        if (page.Kind != BookingPageKind.Appointment)
        {
            throw BookingErrors.SlotTaken();
        }

        var (name, answers, clientIp) = await CheckAsync(page, request, cancellationToken).ConfigureAwait(false);
        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        var token = NewToken();
        var day = request.Start.InZone(zone).Date;
        if (page.RemoteOnly)
        {
            return await BookRemoteAsync(page, calendar, request, day, name, answers, token, clientIp, cancellationToken).ConfigureAwait(false);
        }

        return await db.InTransactionAsync(async ct =>
        {
            var slot = await LockSlotAsync(page, page.CalendarId, day, request.Start, null, ct).ConfigureAwait(false);
            var now = clock.Now();
            var ev = NewEvent(page, zone, slot, name, answers, now);
            var booking = NewBookingRow(page, slot, request, token, clientIp, now);
            booking.EventId = ev.Id;
            AddGuest(booking, page, request, name, answers);
            booking.Customer = await IsCustomerAsync(page, booking.Email, ct).ConfigureAwait(false);
            writer.Add(ev);
            db.Bookings.Add(booking);
            audit.Record(BookingAuditActions.Booked, BookingAuditActions.BookingResourceType, booking.Id.ToString(), null, State(booking), await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
            if (booking.Email is not null && emailOptions.Value.Enabled)
            {
                outbox.Queue(emails.Confirmation(page, booking, token, (await branding.OfAsync(page, ct).ConfigureAwait(false)).Brand));
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await files.ClaimAsync(booking, ct).ConfigureAwait(false);
            return new CreatedBooking(new BookingView(booking, page, slot.Start, slot.End, false), token, emails.AppointmentLink(token));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Validates what the guest entered (<c>400</c>) and the limit per network address (<c>429</c>).</summary>
    internal async Task<(string Name, BookingAnswers Answers, string? ClientIp)> CheckAsync(BookingPage page, NewBooking request, CancellationToken cancellationToken)
    {
        var (answers, errors) = BookingFormValidator.Validate(
            files.Usable(page.Form),
            request.Answers,
            page.DefaultCountry,
            await files.PendingAsync(page, request.Answers, cancellationToken).ConfigureAwait(false),
            files.Limits.MaxCount);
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

        return (name, answers, clientIp);
    }

    /// <summary>The host marked somebody with this email address as a current customer.</summary>
    internal async Task<bool> IsCustomerAsync(BookingPage page, string? email, CancellationToken cancellationToken) =>
        email is not null && await BookingGuestData.OfGuest(db, page.CalendarId, email).AnyAsync(b => b.Customer, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The remote calendar cannot take part in our transaction, and nobody should hold locks while waiting for it. So
    /// the time is reserved here first, then the event is written there, then the appointment counts. The guest's
    /// data only passes through (and into the confirmation mail, when the instance sends any).
    /// </summary>
    private async Task<CreatedBooking> BookRemoteAsync(BookingPage page, Calendar calendar, NewBooking request, LocalDate day, string name, BookingAnswers answers, string token, string? clientIp, CancellationToken cancellationToken)
    {
        var link = await remote.LinkAsync(page, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.RemoteUnavailable();
        if (Window(page, day, day) is not { } window)
        {
            throw BookingErrors.SlotTaken();
        }

        var snapshot = await remote.SnapshotAsync(page, window.Start, window.End, cancellationToken).ConfigureAwait(false);
        var booking = await db.InTransactionAsync(async ct =>
        {
            var slot = await LockSlotAsync(page, link.Id, day, request.Start, snapshot, ct).ConfigureAwait(false);
            var row = NewBookingRow(page, slot, request, token, clientIp, clock.Now());
            remote.Reserve(row, link);
            db.Bookings.Add(row);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return row;
        }, cancellationToken).ConfigureAwait(false);

        await remote.WriteAsync(booking, BookingEvents.Title(page, name, withName: true), BookingEvents.Description(answers), page.Location, cancellationToken).ConfigureAwait(false);

        var guest = NewBookingRow(page, new BookingSlot(booking.StartUtc, booking.EndUtc), request, token, null, booking.CreatedAt);
        guest.Id = booking.Id;
        AddGuest(guest, page, request, name, answers); // for the answer and the mail; never saved
        var confirmed = await db.InTransactionAsync(async ct =>
        {
            var now = clock.Now();
            if (await db.Bookings.Where(b => b.Id == booking.Id).ExecuteUpdateAsync(s => s.SetProperty(b => b.RemoteConfirmedAt, now), ct).ConfigureAwait(false) == 0)
            {
                return false; // took so long that the cleanup came first, or the page was deleted meanwhile
            }

            audit.Record(BookingAuditActions.Booked, BookingAuditActions.BookingResourceType, booking.Id.ToString(), null, State(booking), await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
            if (guest.Email is not null && emailOptions.Value.Enabled)
            {
                outbox.Queue(emails.Confirmation(page, guest, token, (await branding.OfAsync(page, ct).ConfigureAwait(false)).Brand));
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!confirmed)
        {
            await remote.ReleaseAsync(booking).ConfigureAwait(false);
            throw BookingErrors.RemoteUnavailable();
        }

        return new CreatedBooking(new BookingView(guest, page, booking.StartUtc, booking.EndUtc, false, RemoteState.Current), token, emails.AppointmentLink(token));
    }

    /// <summary>Locks everything that decides about the slot, then checks that it is (still) free.</summary>
    /// <param name="target">The calendar or remote calendar that receives the appointment.</param>
    private async Task<BookingSlot> LockSlotAsync(BookingPage page, Guid target, LocalDate day, Instant start, RemoteSnapshot? snapshot, CancellationToken cancellationToken)
    {
        // Always in the same order, so two pages that block each other's calendars cannot deadlock.
        var involved = await db.BookingBusyCalendars.AsNoTracking().Where(b => b.PageId == page.Id).Select(b => b.CalendarId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in involved.Append(page.CalendarId).Append(target).Distinct().Order())
        {
            await db.LockAsync(id, cancellationToken).ConfigureAwait(false);
        }

        var slot = (await FreeAsync(page, day, day, snapshot, cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Start == start);
        return slot == default ? throw BookingErrors.SlotTaken() : slot;
    }

    /// <summary>The appointment without anything the guest entered.</summary>
    internal static Booking NewBookingRow(BookingPage page, BookingSlot slot, NewBooking request, string token, string? clientIp, Instant now) => new()
    {
        Id = Guid.CreateVersion7(),
        PageId = page.Id,
        StartUtc = slot.Start,
        EndUtc = slot.End,
        BufferBeforeMinutes = page.BufferBeforeMinutes,
        BufferAfterMinutes = page.BufferAfterMinutes,
        Locale = UserPreferences.SupportedLocales.Contains(request.Locale, StringComparer.Ordinal) ? request.Locale! : page.Language,
        TimeZone = page.TimeZone,
        TokenHash = HashToken(token),
        ClientIp = clientIp,
        CreatedAt = now,
    };

    internal static void AddGuest(Booking booking, BookingPage page, NewBooking request, string name, BookingAnswers answers)
    {
        booking.Name = name;
        booking.Email = answers.Items.FirstOrDefault(a => a.Type == BookingFieldType.Email)?.Text;
        booking.Answers = answers;
        booking.TimeZone = TimeZoneIds.IsValid(request.TimeZone) && request.TimeZone!.Length <= BookingPage.TimeZoneMaxLength ? request.TimeZone : page.TimeZone;
    }

    /// <summary>The guest's appointment; works for inactive pages too.</summary>
    public async Task<BookingView> LookupAsync(string token, CancellationToken cancellationToken = default)
    {
        var (booking, page) = await ByTokenAsync(token, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return booking.IsRemote
            ? await remote.ViewAsync(booking, page, cancellationToken).ConfigureAwait(false)
            : (await ViewsAsync([booking], page, cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Cancels the guest's appointment until it starts; cancelling again changes nothing.</summary>
    public async Task<BookingView> CancelByGuestAsync(string token, CancellationToken cancellationToken = default)
    {
        var (found, foundPage) = await ByTokenAsync(token, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return found.IsRemote
            ? await CancelRemoteAsync(found, foundPage, hostId: null, cancellationToken).ConfigureAwait(false)
            : await db.InTransactionAsync(async ct =>
            {
                var (booking, page) = await ByTokenAsync(token, forUpdate: true, ct).ConfigureAwait(false);
                return await CancelAsync(booking, page, BookingCancelledBy.Guest, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels an appointment as a manager of the page's calendar.</summary>
    public async Task<BookingView> CancelByHostAsync(Guid actorId, Guid pageId, Guid bookingId, CancellationToken cancellationToken = default)
    {
        var (foundPage, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        var found = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId && b.PageId == pageId, cancellationToken).ConfigureAwait(false)
            ?? throw BookingErrors.BookingNotFound();
        return found.IsRemote
            ? await CancelRemoteAsync(found, foundPage, actorId, cancellationToken).ConfigureAwait(false)
            : await db.InTransactionAsync(async ct =>
            {
                await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
                var (page, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, ct).ConfigureAwait(false);
                var booking = await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId && b.PageId == pageId, ct).ConfigureAwait(false)
                    ?? throw BookingErrors.BookingNotFound();
                return await CancelAsync(booking, page, BookingCancelledBy.Host, ct).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The time is taken until the event is deleted in the remote calendar, which a job does. No mail: the guest's
    /// address is not stored.
    /// </summary>
    /// <param name="hostId">The manager who cancels; null for the guest.</param>
    private async Task<BookingView> CancelRemoteAsync(Booking booking, BookingPage page, Guid? hostId, CancellationToken cancellationToken)
    {
        var by = hostId is null ? BookingCancelledBy.Guest : BookingCancelledBy.Host;
        var view = await remote.ViewAsync(booking, page, cancellationToken).ConfigureAwait(false);
        var now = clock.Now();
        if (view.Cancelled)
        {
            return view;
        }

        if (view.Remote == RemoteState.Disconnected)
        {
            throw BookingErrors.RemoteDisconnected();
        }

        if (view.Start <= now)
        {
            throw BookingErrors.AlreadyStarted();
        }

        return await db.InTransactionAsync(async ct =>
        {
            if (hostId is { } actorId)
            {
                // Again behind the fence: the remote calendar was asked in between, outside of the transaction.
                await pages.FenceAsync(actorId, page.Id, ct).ConfigureAwait(false);
                await pages.LoadAsync(actorId, page.Id, forUpdate: false, ct).ConfigureAwait(false);
            }

            var cancelled = await db.Bookings.Where(b => b.Id == booking.Id && b.CancelledAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.CancelledAt, now).SetProperty(b => b.CancelledBy, by).SetProperty(b => b.StartUtc, view.Start).SetProperty(b => b.EndUtc, view.End), ct).ConfigureAwait(false);
            if (cancelled > 0)
            {
                remote.Delete(booking);
                var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, ct).ConfigureAwait(false);
                audit.Record(BookingAuditActions.Cancelled, BookingAuditActions.BookingResourceType, booking.Id.ToString(), State(booking), new { By = by.ToString().ToLowerInvariant() }, await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            (booking.CancelledAt, booking.CancelledBy) = (now, by);
            return view with { Cancelled = true };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The page's appointments with the answers, newest first (managers).</summary>
    /// <param name="date">Only this date of an event page (<see cref="RegistrationDate.Key"/>).</param>
    public async Task<Page<BookingView>> ListAsync(Guid actorId, Guid pageId, PageRequest request, string? date = null, CancellationToken cancellationToken = default)
    {
        var (page, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        var query = db.Bookings.AsNoTracking().Where(b => b.PageId == pageId && (b.RemoteHref == null || b.RemoteConfirmedAt != null));
        if (date is not null)
        {
            var (eventId, recurrenceId) = RegistrationService.ParseKey(date);
            var ev = (await events.WithExceptionsForLifecycleAsync([eventId], cancellationToken).ConfigureAwait(false)).SingleOrDefault() ?? throw BookingErrors.DateNotFound();
            LocalDateTime? key = recurrenceId is null ? null : EventRecurrences.Find(ev, recurrenceId, includeCancelled: true).RecurrenceId;
            query = query.Where(b => b.Registration && b.EventId == eventId && b.RecurrenceId == key);
        }

        if (request.After is { } after)
        {
            query = query.Where(b => b.Id < after);
        }

        var rows = await query.OrderByDescending(b => b.Id).Take(request.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var existing = await files.ExistingAsync(rows, cancellationToken).ConfigureAwait(false);
        var views = await ViewsAsync(rows, page, cancellationToken).ConfigureAwait(false);
        return request.ToPage([.. views.Select(v => v with { Files = existing })], v => v.Booking.Id);
    }

    internal async Task<(BookingPage Page, Calendar Calendar)> ActiveAsync(string slug, CancellationToken cancellationToken)
    {
        var found = await db.BookingPages.AsNoTracking().Where(p => p.Slug == slug && p.Active && p.TakenDownAt == null)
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
        if (booking is { Registration: true, EventId: { } shared })
        {
            await seats.LockAsync(shared, cancellationToken).ConfigureAwait(false);
        }

        var ev = booking.EventId is { } eventId
            ? (await events.WithExceptionsForLifecycleAsync([eventId], cancellationToken).ConfigureAwait(false)).SingleOrDefault()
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

        if (!booking.Registration)
        {
            ev!.DeletedAt = ev.UpdatedAt = now;
            await writer.ChangedAsync(ev, cancellationToken).ConfigureAwait(false);
        }

        (booking.StartUtc, booking.EndUtc) = (view.Start, view.End);
        booking.CancelledAt = now;
        booking.CancelledBy = by;
        var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, cancellationToken).ConfigureAwait(false);
        audit.Record(BookingAuditActions.Cancelled, BookingAuditActions.BookingResourceType, booking.Id.ToString(), State(booking), new { By = by.ToString().ToLowerInvariant() }, await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false));
        if (booking.Registration)
        {
            await seats.NotifyAsync(page, booking, cancellationToken).ConfigureAwait(false);
        }
        else if (booking.Email is not null && emailOptions.Value.Enabled)
        {
            outbox.Queue(emails.Cancellation(page, booking, (await branding.OfAsync(page, cancellationToken).ConfigureAwait(false)).Brand));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw EventErrors.Changed();
        }

        if (booking is { Registration: true, Status: BookingStatus.Confirmed, EventId: { } freed })
        {
            await seats.PromoteAsync(page, [freed], cancellationToken).ConfigureAwait(false);
        }

        return view with { Cancelled = true };
    }

    private async Task<IReadOnlyList<BookingView>> ViewsAsync(IReadOnlyList<Booking> bookings, BookingPage page, CancellationToken cancellationToken)
    {
        var ids = bookings.Where(b => b.EventId is not null).Select(b => b.EventId!.Value).ToList();
        var byId = (await events.WithExceptionsForLifecycleAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);
        return [.. bookings.Select(b => b.IsRemote ? RemoteBookings.Stored(b, page) : View(b, page, b.EventId is { } id ? byId.GetValueOrDefault(id) : null))];
    }

    private static BookingView View(Booking booking, BookingPage page, Event? ev)
    {
        if (booking.Registration)
        {
            var (start, end, gone) = Registrations.DateOf(booking, ev);
            return new BookingView(booking, page, start, end, gone || booking.CancelledAt is not null);
        }

        var cancelled = booking.CancelledAt is not null || ev is null or { IsDeleted: true } or { Status: EventStatus.Cancelled };
        return ev is null or { IsDeleted: true } or { AllDay: true }
            ? new BookingView(booking, page, booking.StartUtc, booking.EndUtc, cancelled)
            : new BookingView(booking, page, ev.StartUtc, ev.EndUtc, cancelled);
    }

    /// <summary>
    /// Free slots against the target calendar (all its events, whoever may see them) and the additional calendars
    /// (what their adder sees). More events than a window query returns: nothing is offered rather than a taken slot.
    /// </summary>
    /// <param name="snapshot">The busy times of a remote-only page's calendar.</param>
    private async Task<IReadOnlyList<BookingSlot>> FreeAsync(BookingPage page, LocalDate from, LocalDate to, RemoteSnapshot? snapshot, CancellationToken cancellationToken)
    {
        if (Window(page, from, to) is not { } window)
        {
            return [];
        }

        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        var (start, end) = (window.Start, window.End);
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
        var bookings = (await db.Bookings.AsNoTracking().Where(b => !b.Registration && b.EventId != null && ids.Contains(b.EventId.Value))
            .Select(b => new { EventId = b.EventId!.Value, b.PageId, b.BufferBeforeMinutes, b.BufferAfterMinutes })
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(b => b.EventId);

        var busy = new List<BusyTime>(taken.Count);
        if (snapshot is not null)
        {
            busy.AddRange(await remote.BusyAsync(page, zone, snapshot, start, end, cancellationToken).ConfigureAwait(false));
        }

        // The page's appointments in a remote calendar it no longer uses: as booked, that is all we know.
        var elsewhere = await db.Bookings.AsNoTracking()
            .Where(b => b.PageId == page.Id && b.RemoteHref != null && b.CancelledAt == null && b.StartUtc < end && b.EndUtc > start)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        busy.AddRange(elsewhere.Where(b => snapshot is null || b.RemoteLinkId != snapshot.LinkId)
            .Select(b => new BusyTime(b.StartUtc, b.EndUtc, Duration.FromMinutes(b.BufferBeforeMinutes), Duration.FromMinutes(b.BufferAfterMinutes), b.StartUtc.InZone(zone).Date)));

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

        return BookingSlots.Free(page, zone, from, to, clock.Now(), busy);
    }

    /// <summary>The time to look at for slots on these days, or null when none of them can be booked.</summary>
    private Interval? Window(BookingPage page, LocalDate from, LocalDate to)
    {
        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        var today = clock.Now().InZone(zone).Date;
        from = LocalDate.Max(from, today);
        to = LocalDate.Min(to, today.PlusDays(page.MaxDaysAhead));

        // A day more on both sides covers every buffer (at most 24 h).
        return to < from ? null : new Interval(zone.AtStartOfDay(from.PlusDays(-1)).ToInstant(), zone.AtStartOfDay(to.PlusDays(2)).ToInstant());
    }

    private static Event NewEvent(BookingPage page, DateTimeZone zone, BookingSlot slot, string name, BookingAnswers answers, Instant now)
    {
        var ev = new Event
        {
            Id = Guid.CreateVersion7(),
            CalendarId = page.CalendarId,
            Title = BookingEvents.Title(page, name, page.NameInEvent),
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

    internal static object State(Booking booking) => new
    {
        booking.PageId,
        booking.EventId,
        Start = booking.StartUtc.ToDateTimeOffset(),
        End = booking.EndUtc.ToDateTimeOffset(),
    };

    /// <summary>The token of a guest's link; only its hash is stored.</summary>
    internal static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
