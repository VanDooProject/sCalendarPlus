using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Application.Bookings;

/// <summary>
/// Keeps registrations on their occurrence when the host changes a series: occurrences are known by their nominal
/// start, which moves with the series. Staged only; the caller saves.
/// </summary>
internal static class RegistrationDates
{
    private const PeriodUnits Units = PeriodUnits.Days | PeriodUnits.Hours | PeriodUnits.Minutes | PeriodUnits.Seconds;

    /// <summary>The nominal start of a series' first occurrence; null for single events.</summary>
    public static LocalDateTime? FirstOf(Event ev) => ev.Recurrence()?.FirstRecurrenceId;

    /// <summary>After a change of the event's times or recurrence.</summary>
    /// <param name="before"><see cref="FirstOf"/> before the change.</param>
    public static async Task FollowAsync(IAppDbContext db, Event ev, LocalDateTime? before, CancellationToken cancellationToken)
    {
        var now = FirstOf(ev);
        if (before == now)
        {
            return;
        }

        foreach (var booking in await OfEventAsync(db, ev.Id, cancellationToken).ConfigureAwait(false))
        {
            Follow(booking, before, now);
        }
    }

    /// <summary>After "this and following": later dates belong to <paramref name="created"/>, which the page offers too.</summary>
    /// <param name="at">The occurrence the series was split at.</param>
    public static async Task SplitAsync(IAppDbContext db, Event series, Event created, LocalDateTime at, CancellationToken cancellationToken)
    {
        if (await db.BookingPageEvents.AsNoTracking().SingleOrDefaultAsync(e => e.EventId == series.Id, cancellationToken).ConfigureAwait(false) is { } link)
        {
            db.BookingPageEvents.Add(new BookingPageEvent { PageId = link.PageId, EventId = created.Id, MaxAttendees = link.MaxAttendees, CreatedAt = link.CreatedAt });
        }

        var now = FirstOf(created);
        foreach (var booking in (await OfEventAsync(db, series.Id, cancellationToken).ConfigureAwait(false)).Where(b => b.RecurrenceId >= at))
        {
            booking.EventId = created.Id;
            Follow(booking, at, now);
        }
    }

    private static void Follow(Booking booking, LocalDateTime? before, LocalDateTime? now) => booking.RecurrenceId =
        before is { } from && now is { } to ? booking.RecurrenceId?.Plus(Period.Between(from, to, Units))
        : booking.RecurrenceId == before ? now // a single event became a series, or only the first occurrence is left
        : booking.RecurrenceId;

    private static Task<List<Booking>> OfEventAsync(IAppDbContext db, Guid eventId, CancellationToken cancellationToken) =>
        db.Bookings.Where(b => b.Registration && b.EventId == eventId).ToListAsync(cancellationToken);
}
