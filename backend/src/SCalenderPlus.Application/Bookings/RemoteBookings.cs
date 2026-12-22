using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Bookings;

/// <summary>The remote calendar's busy times at <paramref name="FetchedAt"/>.</summary>
public sealed record RemoteSnapshot(Guid LinkId, Instant FetchedAt, IReadOnlyList<RemoteBusyTime> Items);

/// <summary>A remote calendar that can hold a page's appointments.</summary>
/// <param name="Account">Name of the connected account.</param>
/// <param name="NeedsReconnect">The server refused the sign-in.</param>
public sealed record RemoteCalendarChoice(Guid LinkId, string Name, string Account, bool NeedsReconnect);

/// <summary>
/// Appointments that live only in a remote calendar (docs/architecture/booking.md §6): the event there holds name
/// and answers, the <see cref="Booking"/> here only time, buffers, language and the event's address. The row is
/// written first, as a reservation; a cleanup job removes both when the event was never confirmed.
/// </summary>
public sealed class RemoteBookings(IAppDbContext db, IRemoteCalendars remote, CalendarAccessLoader calendars, IJobScheduler jobs, IClock clock)
{
    /// <summary>Well above the time limit of one remote call, so no request is still at work.</summary>
    private static readonly Duration _cleanupDelay = Duration.FromMinutes(2);

    /// <summary>Tolerated difference between the clocks of two api instances.</summary>
    private static readonly Duration _clockTolerance = Duration.FromSeconds(30);

    private const string UidSuffix = "@booking";

    /// <summary>
    /// The page's remote calendar, or null when it is disconnected: the link is gone, or whoever connected it no
    /// longer manages the page's calendar.
    /// </summary>
    public async Task<CalDavLink?> LinkAsync(BookingPage page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.RemoteLinkId is not { } id
            || await db.CalDavLinks.AsNoTracking().Include(l => l.Connection).SingleOrDefaultAsync(l => l.Id == id && l.Mode == CalDavLinkMode.LiveOnly, cancellationToken).ConfigureAwait(false) is not { } link)
        {
            return null;
        }

        var owner = await calendars.PrincipalAsync(link.Connection!.UserId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(owner, [page.CalendarId], cancellationToken).ConfigureAwait(false);
        return visible.Any(v => AccessPolicy.Check(v.Level, CalendarAction.ManageSharing) == AccessCheck.Allowed) ? link : null;
    }

    /// <summary>Reads the busy times now. Anything but a complete answer is an error: a taken time must not be offered.</summary>
    public async Task<RemoteSnapshot> SnapshotAsync(BookingPage page, Instant start, Instant end, CancellationToken cancellationToken)
    {
        var link = await LinkAsync(page, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.RemoteUnavailable();
        var now = clock.Now();
        try
        {
            var busy = await remote.BusyAsync(link.Id, start, end, cancellationToken).ConfigureAwait(false);
            return busy.IsComplete ? new RemoteSnapshot(link.Id, now, busy.Items) : throw BookingErrors.RemoteUnavailable();
        }
        catch (Exception e) when (IsUnavailable(e))
        {
            throw BookingErrors.RemoteUnavailable();
        }
    }

    /// <summary>
    /// The snapshot as busy times, with the buffers of our own appointments. Those made since the snapshot, or not
    /// confirmed yet, are added; a confirmed one that is missing was moved or deleted in the remote calendar.
    /// </summary>
    public async Task<IReadOnlyList<BusyTime>> BusyAsync(BookingPage page, DateTimeZone zone, RemoteSnapshot snapshot, Instant start, Instant end, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(snapshot);
        var ids = snapshot.Items.Select(i => BookingId(i.Uid)).OfType<Guid>().Distinct().ToList();
        var ours = await db.Bookings.AsNoTracking()
            .Where(b => b.RemoteLinkId == snapshot.LinkId && b.CancelledAt == null && (ids.Contains(b.Id) || (b.StartUtc < end && b.EndUtc > start)))
            .ToDictionaryAsync(b => b.Id, cancellationToken).ConfigureAwait(false);

        BusyTime Appointment(Booking b, Instant from, Instant to) => new(
            from,
            to,
            Duration.FromMinutes(b.BufferBeforeMinutes),
            Duration.FromMinutes(b.BufferAfterMinutes),
            b.PageId == page.Id ? from.InZone(zone).Date : null);

        var busy = new List<BusyTime>(snapshot.Items.Count);
        foreach (var item in snapshot.Items)
        {
            if (item is { Start: { } from, End: { } to })
            {
                busy.Add(BookingId(item.Uid) is { } id && ours.TryGetValue(id, out var booking) ? Appointment(booking, from, to) : new BusyTime(from, to));
            }
            else if (page.AllDayEventsBlock && item is { StartDate: { } first, EndDate: { } last })
            {
                busy.Add(new BusyTime(zone.AtStartOfDay(first).ToInstant(), zone.AtStartOfDay(last).ToInstant()));
            }
        }

        busy.AddRange(ours.Values
            .Where(b => !ids.Contains(b.Id) && (b.RemoteConfirmedAt is not { } confirmed || confirmed >= snapshot.FetchedAt - _clockTolerance))
            .Select(b => Appointment(b, b.StartUtc, b.EndUtc)));
        return busy;
    }

    /// <summary>Points a new booking at its future event and stages the cleanup in case it is never confirmed.</summary>
    public void Reserve(Booking booking, CalDavLink link)
    {
        ArgumentNullException.ThrowIfNull(booking);
        ArgumentNullException.ThrowIfNull(link);
        booking.RemoteLinkId = link.Id;
        booking.RemoteHref = RemoteCalendars.HrefFor(new Uri(link.Url), Uid(booking.Id));
        jobs.Enqueue(
            RemoteBookingCleanupHandler.JobType,
            new RemoteBookingCleanup(link.Id, booking.RemoteHref, booking.Id, OnlyIfUnconfirmed: true),
            new EnqueueOptions(clock.Now() + _cleanupDelay, RemoteBookingCleanupHandler.MaxAttempts));
    }

    /// <summary>Writes the event; when that fails the reservation is released and the cleanup job removes what may have arrived.</summary>
    public async Task WriteAsync(Booking booking, string title, string? description, string? location, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(booking);
        try
        {
            await remote.CreateAsync(booking.RemoteLinkId!.Value, new RemoteEvent(Uid(booking.Id), title, description, location, booking.StartUtc, booking.EndUtc), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnavailable(e))
        {
            await ReleaseAsync(booking).ConfigureAwait(false);
            throw BookingErrors.RemoteUnavailable();
        }
    }

    /// <summary>
    /// Gives up a reservation: the time is free again, and a job deletes the event, which may still arrive. Not
    /// cancellable, since the guest is told that nothing was booked.
    /// </summary>
    public Task ReleaseAsync(Booking booking) =>
        db.InTransactionAsync(async ct =>
        {
            await db.Bookings.Where(b => b.Id == booking.Id && b.RemoteConfirmedAt == null).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (booking.RemoteLinkId is null || await db.Bookings.AnyAsync(b => b.Id == booking.Id, ct).ConfigureAwait(false))
            {
                return false; // disconnected, or confirmed at the last moment
            }

            Delete(booking, _cleanupDelay);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, CancellationToken.None);

    /// <summary>The appointment as the remote calendar has it now; as booked when that cannot be read.</summary>
    public async Task<BookingView> ViewAsync(Booking booking, BookingPage page, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(booking);
        var view = Stored(booking, page);
        if (view.Cancelled || booking.RemoteLinkId is not { } linkId)
        {
            return view;
        }

        try
        {
            return await remote.GetAsync(linkId, booking.RemoteHref!, cancellationToken).ConfigureAwait(false) switch
            {
                null or { Cancelled: true } => view with { Cancelled = true, Remote = RemoteState.Current },
                var ev => view with { Start = ev.Start, End = ev.End, Remote = RemoteState.Current },
            };
        }
        catch (Exception e) when (IsUnavailable(e))
        {
            return view;
        }
    }

    /// <summary>What we know without asking the remote calendar.</summary>
    public static BookingView Stored(Booking booking, BookingPage page)
    {
        ArgumentNullException.ThrowIfNull(booking);
        return new BookingView(booking, page, booking.StartUtc, booking.EndUtc, booking.CancelledAt is not null, booking.RemoteLinkId is null ? RemoteState.Disconnected : RemoteState.AsBooked);
    }

    /// <summary>Stages the deletion of the event; it is repeated until the remote calendar confirms it.</summary>
    public void Delete(Booking booking, Duration delay = default)
    {
        ArgumentNullException.ThrowIfNull(booking);
        jobs.Enqueue(
            RemoteBookingCleanupHandler.JobType,
            new RemoteBookingCleanup(booking.RemoteLinkId!.Value, booking.RemoteHref!, booking.Id, OnlyIfUnconfirmed: false),
            new EnqueueOptions(clock.Now() + delay, RemoteBookingCleanupHandler.MaxAttempts));
    }

    /// <summary>No answer, no access, or the link was removed while we were at it.</summary>
    private static bool IsUnavailable(Exception e) =>
        e is RemoteCalendarUnreachableException or RemoteCalendarAccessDeniedException or AppException { Code: ErrorCodes.NotFound };

    private static string Uid(Guid bookingId) => bookingId + UidSuffix;

    private static Guid? BookingId(string uid) =>
        uid.EndsWith(UidSuffix, StringComparison.Ordinal) && Guid.TryParse(uid.AsSpan(0, uid.Length - UidSuffix.Length), out var id) ? id : null;
}

/// <param name="OnlyIfUnconfirmed">True: give up the reservation if it is still there and was never confirmed. False: delete the event.</param>
public sealed record RemoteBookingCleanup(Guid LinkId, string Href, Guid BookingId, bool OnlyIfUnconfirmed);

/// <summary>Deletes events of cancelled or never confirmed remote-only appointments, with retries while the server is down.</summary>
public sealed class RemoteBookingCleanupHandler(IAppDbContext db, IRemoteCalendars remote, RemoteBookings bookings) : JobHandler<RemoteBookingCleanup>
{
    public const string JobType = "booking.remote_cleanup";

    /// <summary>With the queue's longest pause between attempts this covers outages of several days.</summary>
    public const int MaxAttempts = 100;

    public override string Type => JobType;

    protected override async Task HandleAsync(RemoteBookingCleanup payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.OnlyIfUnconfirmed)
        {
            // A missing booking says nothing: it may have been confirmed and deleted by age since, and its event stays.
            if (await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == payload.BookingId && b.RemoteConfirmedAt == null, cancellationToken).ConfigureAwait(false) is { } reservation)
            {
                await bookings.ReleaseAsync(reservation).ConfigureAwait(false);
            }

            return;
        }

        if (await db.CalDavLinks.AnyAsync(l => l.Id == payload.LinkId, cancellationToken).ConfigureAwait(false))
        {
            await remote.DeleteAsync(payload.LinkId, payload.Href, cancellationToken).ConfigureAwait(false);
        }
    }
}
