using NodaTime;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Core.Bookings;

/// <summary>What a guest who registers for a date now gets.</summary>
public enum RegistrationState
{
    /// <summary>A place, or a request to the host.</summary>
    Open,

    /// <summary>Full: a place on the waiting list.</summary>
    Waitlist,

    Full,

    /// <summary>Registration ended (or the date began).</summary>
    Closed,
}

/// <summary>Registrations of one date by status, without cancelled ones.</summary>
public readonly record struct RegistrationCounts(int Confirmed, int Pending, int Waitlisted);

/// <summary>Rules of registrations for events (docs/architecture/booking.md §7).</summary>
public static class Registrations
{
    /// <summary>Only confirmed guests take a place: a request may wait although others got the last one.</summary>
    public static RegistrationState StateOf(BookingPage page, int? maxAttendees, int confirmed, Instant start, Instant now)
    {
        ArgumentNullException.ThrowIfNull(page);
        return start <= now || start < now + Duration.FromMinutes(page.MinNoticeMinutes) ? RegistrationState.Closed
            : maxAttendees is not { } max || confirmed < max ? RegistrationState.Open
            : page.Waitlist ? RegistrationState.Waitlist
            : RegistrationState.Full;
    }

    /// <summary>The time of the registration's date now and whether it takes place; without the date, the time as registered.</summary>
    public static (Instant Start, Instant End, bool Cancelled) DateOf(Booking booking, Event? ev)
    {
        ArgumentNullException.ThrowIfNull(booking);
        var gone = (booking.StartUtc, booking.EndUtc, true);
        if (ev is null or { IsDeleted: true } || ev.IsSeries != booking.RecurrenceId is not null)
        {
            return gone;
        }

        var occurrence = booking.RecurrenceId is { } id ? ev.FindOccurrence(id) : null;
        if (ev.IsSeries && occurrence is null)
        {
            return gone;
        }

        var cancelled = (occurrence?.Status ?? ev.Status) == EventStatus.Cancelled;
        var times = occurrence?.Times ?? ev.Times;
        return times.AllDay ? (booking.StartUtc, booking.EndUtc, cancelled) : (times.StartUtc, times.EndUtc, cancelled);
    }
}
