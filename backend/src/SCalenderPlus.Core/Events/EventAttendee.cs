using NodaTime;

namespace SCalenderPlus.Core.Events;

/// <summary>iCalendar <c>PARTSTAT</c> of an attendee, stored as <c>smallint</c>.</summary>
public enum AttendeeStatus : short
{
    NeedsAction = 0,
    Accepted = 1,
    Declined = 2,
    Tentative = 3,
}

/// <summary>
/// A user invited to an event (<c>event_attendees</c>, data-model.md §4) and their answer. An invitation covers the
/// whole event (a series: all its occurrences) and gives no access by itself: people who cannot read the event get a
/// <c>user → read</c> override with it (permissions.md §4.6), remembered in <see cref="SharedByInvite"/>.
/// </summary>
public sealed class EventAttendee
{
    /// <summary>Attendees per event.</summary>
    public const int MaxPerEvent = 200;

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>iCalendar <c>ROLE=OPT-PARTICIPANT</c>.</summary>
    public bool Optional { get; set; }

    public AttendeeStatus Status { get; set; }

    /// <summary>The invitation added the user's <c>read</c> override (there was none): withdrawing it removes the override too.</summary>
    public bool SharedByInvite { get; set; }

    /// <summary>Who invited them (no FK, kept as tombstone).</summary>
    public Guid InvitedBy { get; set; }

    public Instant InvitedAt { get; set; }

    /// <summary>Null until the first answer.</summary>
    public Instant? RespondedAt { get; set; }

    /// <summary>The same invitation and answer for <paramref name="eventId"/> (split of a series).</summary>
    public EventAttendee CopyTo(Guid eventId) => new()
    {
        EventId = eventId,
        UserId = UserId,
        Optional = Optional,
        Status = Status,
        SharedByInvite = SharedByInvite,
        InvitedBy = InvitedBy,
        InvitedAt = InvitedAt,
        RespondedAt = RespondedAt,
    };
}
