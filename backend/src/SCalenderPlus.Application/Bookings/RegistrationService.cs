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
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Bookings;

/// <summary>A date guests can register for: an event, or one occurrence of a series.</summary>
/// <param name="Key"><c>{eventId}</c> or <c>{eventId}:{recurrenceId}</c>, like the api's occurrence ids.</param>
/// <param name="MaxAttendees">Null = unlimited.</param>
/// <param name="Cancelled">Does not take place (managers only; guests don't get it).</param>
public sealed record RegistrationDate(
    string Key,
    Event Event,
    LocalDateTime? RecurrenceId,
    string Title,
    Instant Start,
    Instant End,
    bool Cancelled,
    int? MaxAttendees,
    RegistrationCounts Counts,
    RegistrationState State);

/// <summary>Why guests cannot register for a linked event.</summary>
public enum LinkedEventProblem
{
    /// <summary>The event was moved to another calendar.</summary>
    OtherCalendar,

    /// <summary>It has no time of day.</summary>
    AllDay,
}

public sealed record LinkedEvent(BookingPageEvent Link, Event Event, LinkedEventProblem? Problem);

/// <param name="Truncated">There are more dates than are listed.</param>
public sealed record PageDates(BookingPage Page, IReadOnlyList<LinkedEvent> Events, IReadOnlyList<RegistrationDate> Dates, bool Truncated);

/// <summary>The registrations of an event for its readers.</summary>
/// <param name="Page">Null: nobody can register for the event.</param>
/// <param name="CanManage">The actor manages the page.</param>
/// <param name="Names">Confirmed guests; null when only managers may know them.</param>
public sealed record EventRegistrations(BookingPage? Page, bool CanManage, RegistrationDate? Date, IReadOnlyList<string>? Names);

/// <summary>
/// Registration for events (docs/architecture/booking.md §7): a page of kind <c>event</c> holds the form and the rules
/// and is linked to any number of events; guests pick one of the dates. The host may approve every guest, limit the
/// guests per date and keep a waiting list. Appointments: <see cref="BookingService"/>.
/// </summary>
public sealed class RegistrationService(
    IAppDbContext db,
    BookingPageService pages,
    BookingService bookings,
    RegistrationSeats seats,
    BookingFiles files,
    EventQueryService queries,
    EventService events,
    EventOccurrenceService occurrences,
    CalendarAccessLoader calendars,
    BookingEmails emails,
    PageBranding branding,
    IEmailOutbox outbox,
    IOptions<EmailOptions> emailOptions,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>Dates in one answer.</summary>
    public const int MaxDates = 200;

    /// <summary>What guests can choose from: the coming dates, full ones included.</summary>
    public async Task<PageDates> PublicDatesAsync(string slug, CancellationToken cancellationToken = default)
    {
        var page = await bookings.PublicPageAsync(slug, cancellationToken).ConfigureAwait(false);
        var found = await DatesAsync(page, withPast: false, cancellationToken).ConfigureAwait(false);
        return found with { Dates = [.. found.Dates.Where(d => !d.Cancelled)] };
    }

    /// <summary>The linked events and their dates with the numbers of guests, past dates only with guests (managers).</summary>
    public async Task<PageDates> ListAsync(Guid actorId, Guid pageId, CancellationToken cancellationToken = default) =>
        await DatesAsync(await EventPageAsync(actorId, pageId, cancellationToken).ConfigureAwait(false), withPast: true, cancellationToken).ConfigureAwait(false);

    /// <summary>Lets guests register for an event of the page's calendar, or changes its maximum.</summary>
    /// <param name="maxAttendees">Null: the page's.</param>
    public Task<PageDates> LinkAsync(Guid actorId, Guid pageId, Guid eventId, int? maxAttendees, CancellationToken cancellationToken = default)
    {
        if (maxAttendees is < 1 or > BookingPage.AttendeesLimit)
        {
            throw Validation.Failed("maxAttendees", $"Use 1 to {BookingPage.AttendeesLimit}.");
        }

        return db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var page = await EventPageAsync(actorId, pageId, ct).ConfigureAwait(false);
            await db.LockAsync(pageId, ct).ConfigureAwait(false);
            var link = await db.BookingPageEvents.SingleOrDefaultAsync(e => e.EventId == eventId, ct).ConfigureAwait(false);
            if (link is null)
            {
                var ev = (await queries.GetAsync(actorId, eventId, cancellationToken: ct).ConfigureAwait(false)).Event;
                if (Problem(page, ev) is { } problem)
                {
                    throw Validation.Failed("eventId", problem == LinkedEventProblem.AllDay ? "Give the event a start and an end time first." : "Pick an event of the booking page's calendar.");
                }

                if (await db.BookingPageEvents.CountAsync(e => e.PageId == pageId, ct).ConfigureAwait(false) >= BookingPage.MaxEventsPerPage)
                {
                    throw Validation.Failed("eventId", $"A booking page has at most {BookingPage.MaxEventsPerPage} events.");
                }

                db.BookingPageEvents.Add(new BookingPageEvent { PageId = pageId, EventId = eventId, MaxAttendees = maxAttendees, CreatedAt = clock.Now() });
                await RecordAsync(BookingAuditActions.EventLinked, BookingAuditActions.PageResourceType, page, pageId, new { EventId = eventId, MaxAttendees = maxAttendees }, ct).ConfigureAwait(false);
            }
            else if (link.PageId != pageId)
            {
                throw BookingErrors.EventLinkedElsewhere();
            }
            else
            {
                link.MaxAttendees = maxAttendees;
            }

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                throw BookingErrors.EventLinkedElsewhere(); // another page was faster
            }

            await seats.PromoteAsync(page, [eventId], ct).ConfigureAwait(false);
            return await DatesAsync(page, withPast: true, ct).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Ends registration for an event; guests who registered keep their place.</summary>
    public Task UnlinkAsync(Guid actorId, Guid pageId, Guid eventId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var page = await EventPageAsync(actorId, pageId, ct).ConfigureAwait(false);
            if (await db.BookingPageEvents.SingleOrDefaultAsync(e => e.PageId == pageId && e.EventId == eventId, ct).ConfigureAwait(false) is { } link)
            {
                db.BookingPageEvents.Remove(link);
                await RecordAsync(BookingAuditActions.EventUnlinked, BookingAuditActions.PageResourceType, page, pageId, new { EventId = eventId }, ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>Registers a guest for a date: with a place, waiting for the host, or on the waiting list.</summary>
    /// <param name="date"><see cref="RegistrationDate.Key"/>.</param>
    public async Task<CreatedBooking> RegisterAsync(string slug, string date, NewBooking request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (page, calendar) = await bookings.ActiveAsync(slug, cancellationToken).ConfigureAwait(false);
        if (page.Kind != BookingPageKind.Event)
        {
            throw BookingErrors.DateNotFound();
        }

        var guest = await bookings.CheckAsync(page, request, cancellationToken).ConfigureAwait(false);
        var (eventId, recurrenceId) = ParseKey(date);
        return await db.InTransactionAsync(async ct =>
        {
            await seats.LockAsync(eventId, ct).ConfigureAwait(false);
            var link = await db.BookingPageEvents.AsNoTracking().SingleOrDefaultAsync(e => e.PageId == page.Id && e.EventId == eventId, ct).ConfigureAwait(false) ?? throw BookingErrors.DateNotFound();
            var ev = await LiveAsync(eventId, ct).ConfigureAwait(false);
            var chosen = ev is not null && Problem(page, ev) is null ? Find(ev, recurrenceId) : null;
            if (chosen is not { } at || at.Status == EventStatus.Cancelled)
            {
                throw BookingErrors.DateNotFound();
            }

            var now = clock.Now();
            var max = link.MaxAttendees ?? page.MaxAttendees;
            var state = Registrations.StateOf(page, max, max is null ? 0 : await seats.ConfirmedAsync(eventId, at.RecurrenceId, ct).ConfigureAwait(false), at.Times.StartUtc, now);
            if (state is RegistrationState.Full or RegistrationState.Closed || (recurrenceId is not null && !InHorizon(page, at.Times.StartUtc, now)))
            {
                throw BookingErrors.DateNotOpen(state == RegistrationState.Full);
            }

            var token = BookingService.NewToken();
            var booking = BookingService.NewBookingRow(page, new BookingSlot(at.Times.StartUtc, at.Times.EndUtc), request, token, guest.ClientIp, now);
            (booking.Registration, booking.EventId, booking.RecurrenceId) = (true, eventId, at.RecurrenceId);
            booking.BufferBeforeMinutes = booking.BufferAfterMinutes = 0;
            booking.Status = state == RegistrationState.Waitlist ? BookingStatus.Waitlisted : page.RequiresApproval ? BookingStatus.Pending : BookingStatus.Confirmed;
            BookingService.AddGuest(booking, page, request, guest.Name, guest.Answers);
            booking.Customer = await bookings.IsCustomerAsync(page, booking.Email, ct).ConfigureAwait(false);
            db.Bookings.Add(booking);
            audit.Record(BookingAuditActions.Booked, BookingAuditActions.BookingResourceType, booking.Id.ToString(), null, BookingService.State(booking), await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
            if (booking.Email is not null && emailOptions.Value.Enabled)
            {
                outbox.Queue(emails.Registered(page, booking, token, (await branding.OfAsync(page, ct).ConfigureAwait(false)).Brand));
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await files.ClaimAsync(booking, ct).ConfigureAwait(false);
            return new CreatedBooking(new BookingView(booking, page, booking.StartUtc, booking.EndUtc, false), token, emails.AppointmentLink(token));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Approves or declines a guest who waits for a decision or on the waiting list; a declined one can still be
    /// approved. Approving a full date is refused: the maximum counts for the host too.
    /// </summary>
    /// <param name="message">Shown to the guest, and in the mail.</param>
    public Task<BookingView> DecideAsync(Guid actorId, Guid pageId, Guid bookingId, bool approve, string? message, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var page = await EventPageAsync(actorId, pageId, ct).ConfigureAwait(false);
            var eventId = await db.Bookings.Where(b => b.Id == bookingId && b.PageId == pageId).Select(b => b.EventId).SingleOrDefaultAsync(ct).ConfigureAwait(false) ?? throw BookingErrors.BookingNotFound();
            await seats.LockAsync(eventId, ct).ConfigureAwait(false);
            var booking = await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId, ct).ConfigureAwait(false) ?? throw BookingErrors.BookingNotFound();
            var (start, end, cancelled) = Registrations.DateOf(booking, await LiveAsync(eventId, ct).ConfigureAwait(false));
            var wanted = approve ? BookingStatus.Confirmed : BookingStatus.Declined;
            if (cancelled || booking.CancelledAt is not null || booking.Status == wanted || booking.Status == BookingStatus.Confirmed || start <= clock.Now())
            {
                throw BookingErrors.NotWaiting();
            }

            var link = await db.BookingPageEvents.AsNoTracking().SingleOrDefaultAsync(e => e.EventId == eventId, ct).ConfigureAwait(false);
            if (approve && (link?.MaxAttendees ?? page.MaxAttendees) is { } max && await seats.ConfirmedAsync(eventId, booking.RecurrenceId, ct).ConfigureAwait(false) >= max)
            {
                throw BookingErrors.DateFull();
            }

            booking.Status = wanted;
            booking.HostMessage = Message(message);
            (booking.StartUtc, booking.EndUtc) = (start, end);
            await seats.NotifyAsync(page, booking, ct).ConfigureAwait(false);
            await RecordAsync(approve ? BookingAuditActions.Approved : BookingAuditActions.Declined, BookingAuditActions.BookingResourceType, page, booking.Id, null, ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return new BookingView(booking, page, start, end, false);
        }, cancellationToken);

    /// <summary>Cancels a date: all its guests are told, and the event (or the occurrence) is deleted in the calendar.</summary>
    public Task CancelDateAsync(Guid actorId, Guid pageId, string date, string? message, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var page = await EventPageAsync(actorId, pageId, ct).ConfigureAwait(false);
            var (eventId, recurrenceId) = ParseKey(date);
            await seats.LockAsync(eventId, ct).ConfigureAwait(false);
            if (!await db.BookingPageEvents.AnyAsync(e => e.PageId == pageId && e.EventId == eventId, ct).ConfigureAwait(false)
                || await LiveAsync(eventId, ct).ConfigureAwait(false) is not { } ev
                || Find(ev, recurrenceId) is not { } at)
            {
                throw BookingErrors.DateNotFound();
            }

            var now = clock.Now();
            if (at.Times.StartUtc <= now)
            {
                throw BookingErrors.AlreadyStarted();
            }

            var text = Message(message);
            foreach (var booking in await RegistrationSeats.Active(db, eventId, at.RecurrenceId).ToListAsync(ct).ConfigureAwait(false))
            {
                (booking.StartUtc, booking.EndUtc) = (at.Times.StartUtc, at.Times.EndUtc);
                (booking.CancelledAt, booking.CancelledBy, booking.HostMessage) = (now, BookingCancelledBy.Host, text);
                if (booking.Status != BookingStatus.Declined)
                {
                    await seats.NotifyAsync(page, booking, ct).ConfigureAwait(false);
                }

                await RecordAsync(BookingAuditActions.Cancelled, BookingAuditActions.BookingResourceType, page, booking.Id, new { By = "host" }, ct).ConfigureAwait(false);
            }

            // Saves everything; needs the same rights as deleting the event in the calendar.
            if (recurrenceId is null)
            {
                await events.DeleteAsync(actorId, eventId, cancellationToken: ct).ConfigureAwait(false);
            }
            else
            {
                await occurrences.CancelAsync(actorId, eventId, recurrenceId, cancellationToken: ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>The registrations of an event or occurrence for everyone who sees its details.</summary>
    public async Task<EventRegistrations> OfEventAsync(Guid actorId, Guid eventId, string? recurrenceId, CancellationToken cancellationToken = default)
    {
        var view = await queries.GetAsync(actorId, eventId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (AccessPolicy.Check(view.Level, EventAction.ViewDetails) != AccessCheck.Allowed)
        {
            throw EventErrors.InsufficientLevel(AccessPolicy.RequiredLevel(EventAction.ViewDetails), view.Level);
        }

        var link = await db.BookingPageEvents.AsNoTracking().SingleOrDefaultAsync(e => e.EventId == eventId, cancellationToken).ConfigureAwait(false);
        var page = link is null ? null : await db.BookingPages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == link.PageId, cancellationToken).ConfigureAwait(false);
        if (page is null || (view.Event.IsSeries && recurrenceId is null) || Find(view.Event, recurrenceId) is not { } at)
        {
            return new EventRegistrations(null, false, null, null);
        }

        var access = await calendars.LoadAsync(actorId, page.CalendarId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var manages = AccessPolicy.Check(access.Level, CalendarAction.ManageSharing) == AccessCheck.Allowed;
        var counts = (await CountsAsync([eventId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault((eventId, at.RecurrenceId));
        var names = manages || page.NameInEvent
            ? await RegistrationSeats.Active(db, eventId, at.RecurrenceId).Where(b => b.Status == BookingStatus.Confirmed).OrderBy(b => b.Name).ThenBy(b => b.Id).Select(b => b.Name).ToListAsync(cancellationToken).ConfigureAwait(false)
            : null;
        return new EventRegistrations(page, manages, Date(page, link!, view.Event, at, counts), names);
    }

    /// <summary>
    /// The registration of events that visitors of a website see, by <see cref="RegistrationDate.Key"/>: only coming
    /// dates of active pages, and only for events whose details the visitor may see (<see cref="EventView.Level"/>).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, (BookingPage Page, RegistrationDate Date)>> OfWindowAsync(IEnumerable<EventView> items, CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var visible = items.Where(v => AccessPolicy.Check(v.Level, EventAction.ViewDetails) == AccessCheck.Allowed).ToList();
        var ids = visible.Select(v => v.Event.Id).Distinct().ToList();
        var links = await db.BookingPageEvents.AsNoTracking().Where(e => ids.Contains(e.EventId))
            .Join(db.BookingPages.AsNoTracking().Where(p => p.Active && p.TakenDownAt == null), e => e.PageId, p => p.Id, (e, p) => new { Link = e, Page = p })
            .ToDictionaryAsync(x => x.Link.EventId, cancellationToken).ConfigureAwait(false);
        var found = new Dictionary<string, (BookingPage, RegistrationDate)>(StringComparer.Ordinal);
        if (links.Count == 0)
        {
            return found;
        }

        var counts = await CountsAsync([.. links.Keys], cancellationToken).ConfigureAwait(false);
        foreach (var view in visible)
        {
            if (!links.TryGetValue(view.Event.Id, out var linked) || Problem(linked.Page, view.Event) is not null)
            {
                continue;
            }

            var at = view.Occurrence is { } o ? Of(o) : Single(view.Event);
            if (at.Status == EventStatus.Cancelled || at.Times.StartUtc <= now
                || (view.Occurrence is not null && !InHorizon(linked.Page, at.Times.StartUtc, now)))
            {
                continue;
            }

            var date = Date(linked.Page, linked.Link, view.Event, at, counts.GetValueOrDefault((view.Event.Id, at.RecurrenceId)));
            found[date.Key] = (linked.Page, date);
        }

        return found;
    }

    /// <summary>Splits a <see cref="RegistrationDate.Key"/>.</summary>
    internal static (Guid EventId, string? RecurrenceId) ParseKey(string? key)
    {
        var parts = (key ?? string.Empty).Split(':', 2);
        return Guid.TryParse(parts[0], out var id) ? (id, parts.Length == 2 ? parts[1] : null) : throw BookingErrors.DateNotFound();
    }

    /// <summary>The page, for managers; other kinds have no dates.</summary>
    private async Task<BookingPage> EventPageAsync(Guid actorId, Guid pageId, CancellationToken cancellationToken)
    {
        var (page, _, _) = await pages.LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return page.Kind == BookingPageKind.Event ? page : throw BookingErrors.DateNotFound();
    }

    private async Task<PageDates> DatesAsync(BookingPage page, bool withPast, CancellationToken cancellationToken)
    {
        if (page.Kind != BookingPageKind.Event)
        {
            return new PageDates(page, [], [], false);
        }

        var links = await db.BookingPageEvents.AsNoTracking().Where(e => e.PageId == page.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = links.Select(l => l.EventId).ToList();
        var byId = (await queries.WithExceptionsForLifecycleAsync(ids, cancellationToken).ConfigureAwait(false)).Where(e => !e.IsDeleted).ToDictionary(e => e.Id);
        var counts = await CountsAsync(ids, cancellationToken).ConfigureAwait(false);
        var now = clock.Now();
        var linked = new List<LinkedEvent>();
        var dates = new List<RegistrationDate>();
        var truncated = false;
        foreach (var link in links)
        {
            if (byId.GetValueOrDefault(link.EventId) is not { } ev)
            {
                continue;
            }

            var problem = Problem(page, ev);
            linked.Add(new LinkedEvent(link, ev, problem));
            if (problem is not null)
            {
                continue;
            }

            var found = new Dictionary<LocalDateTime, EventOccurrence>();
            if (ev.IsSeries)
            {
                var coming = ev.Occurrences(now, now + Duration.FromDays(page.MaxDaysAhead), MaxDates);
                truncated |= coming.Truncated;
                foreach (var occurrence in coming.Items)
                {
                    found[occurrence.RecurrenceId] = occurrence;
                }

                // Dates with guests, wherever they are.
                foreach (var id in withPast ? counts.Keys.Where(k => k.EventId == ev.Id && k.RecurrenceId is not null).Select(k => k.RecurrenceId!.Value) : [])
                {
                    if (!found.ContainsKey(id) && ev.FindOccurrence(id) is { } booked)
                    {
                        found[id] = booked;
                    }
                }
            }

            var all = ev.IsSeries ? found.Values.Select(Of) : [Single(ev)];
            dates.AddRange(all.Select(at => Date(page, link, ev, at, counts.GetValueOrDefault((ev.Id, at.RecurrenceId)))).Where(d => withPast || d.Start > now));
        }

        dates.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : string.CompareOrdinal(a.Key, b.Key));

        // Coming dates matter most: past ones (in front) go first when there are too many.
        var past = dates.Count(d => d.Start <= now);
        var skip = Math.Min(past, Math.Max(0, dates.Count - MaxDates));
        return new PageDates(page, [.. linked.OrderBy(l => l.Event.StartUtc)], [.. dates.Skip(skip).Take(MaxDates)], truncated || dates.Count > MaxDates);
    }

    private async Task<Dictionary<(Guid EventId, LocalDateTime? RecurrenceId), RegistrationCounts>> CountsAsync(List<Guid> eventIds, CancellationToken cancellationToken)
    {
        var rows = await db.Bookings.AsNoTracking()
            .Where(b => b.Registration && b.CancelledAt == null && b.EventId != null && eventIds.Contains(b.EventId.Value))
            .GroupBy(b => new { b.EventId, b.RecurrenceId, b.Status })
            .Select(g => new { g.Key.EventId, g.Key.RecurrenceId, g.Key.Status, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => (r.EventId!.Value, r.RecurrenceId)).ToDictionary(g => g.Key, g =>
        {
            int Of(BookingStatus status) => g.Where(r => r.Status == status).Sum(r => r.Count);
            return new RegistrationCounts(Of(BookingStatus.Confirmed), Of(BookingStatus.Pending), Of(BookingStatus.Waitlisted));
        });
    }

    private RegistrationDate Date(BookingPage page, BookingPageEvent link, Event ev, At at, RegistrationCounts counts)
    {
        var max = link.MaxAttendees ?? page.MaxAttendees;
        var cancelled = at.Status == EventStatus.Cancelled;
        return new RegistrationDate(
            at.Id is null ? ev.Id.ToString() : $"{ev.Id}:{at.Id}",
            ev,
            at.RecurrenceId,
            at.Title,
            at.Times.StartUtc,
            at.Times.EndUtc,
            cancelled,
            max,
            counts,
            cancelled ? RegistrationState.Closed : Registrations.StateOf(page, max, counts.Confirmed, at.Times.StartUtc, clock.Now()));
    }

    private async Task<Event?> LiveAsync(Guid eventId, CancellationToken cancellationToken) =>
        (await queries.WithExceptionsForLifecycleAsync([eventId], cancellationToken).ConfigureAwait(false)).SingleOrDefault(e => !e.IsDeleted);

    /// <summary>The date with the api recurrence id (null for single events); null when there is none.</summary>
    private static At? Find(Event ev, string? recurrenceId)
    {
        if (ev.IsSeries != recurrenceId is not null)
        {
            return null;
        }

        if (recurrenceId is null)
        {
            return Single(ev);
        }

        try
        {
            return Of(EventRecurrences.Find(ev, recurrenceId));
        }
        catch (Errors.AppException)
        {
            return null;
        }
    }

    private static At Of(EventOccurrence o) => new(o.RecurrenceId, EventRecurrences.Format(o.Original), o.Title, o.Times, o.Status);

    private static At Single(Event ev) => new(null, null, ev.Title, ev.Times, ev.Status);

    private static LinkedEventProblem? Problem(BookingPage page, Event ev) =>
        ev.CalendarId != page.CalendarId ? LinkedEventProblem.OtherCalendar
        : ev.AllDay ? LinkedEventProblem.AllDay
        : null;

    private static bool InHorizon(BookingPage page, Instant start, Instant now) => start <= now + Duration.FromDays(page.MaxDaysAhead);

    private static string? Message(string? message) => EventService.Optional(message ?? string.Empty, Booking.HostMessageMaxLength, "message");

    private async Task RecordAsync(string action, string type, BookingPage page, Guid id, object? after, CancellationToken cancellationToken)
    {
        var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, cancellationToken).ConfigureAwait(false);
        audit.Record(action, type, id.ToString(), null, after, await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw EventErrors.Changed();
        }
    }

    /// <summary>A single event (without ids) or an occurrence at its current time.</summary>
    private sealed record At(LocalDateTime? RecurrenceId, string? Id, string Title, EventTimes Times, EventStatus Status);
}
