using NodaTime;

namespace SCalendarPlus.Core.CalDav;

/// <summary>
/// The resource name a CalDAV client chose for an event it created (<c>caldav_resources</c>): clients expect the
/// event at the URL they <c>PUT</c> it to. Events without a row are served as <c>{eventId}.ics</c>. The row belongs
/// to one calendar: after a move the event gets its default name in the new calendar.
/// </summary>
public sealed class CalDavResource
{
    public const int NameMaxLength = 255;

    public Guid EventId { get; set; }

    public Guid CalendarId { get; set; }

    /// <summary>The last path segment, decoded (e.g. <c>4F2A….ics</c>).</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// The reminders a user set for an event in their calendar app (<c>event_alarms</c>): the raw <c>VALARM</c>
/// components, given back to that user's CalDAV clients only. Reminders are personal, so they are no part of the
/// event and never reach anyone else.
/// </summary>
public sealed class EventAlarms
{
    /// <summary>Largest stored text.</summary>
    public const int MaxLength = 16_384;

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>One or more <c>BEGIN:VALARM … END:VALARM</c> components.</summary>
    public string Alarms { get; set; } = string.Empty;

    public Instant UpdatedAt { get; set; }
}
