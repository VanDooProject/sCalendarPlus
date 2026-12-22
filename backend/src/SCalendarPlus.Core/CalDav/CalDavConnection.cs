using NodaTime;

namespace SCalendarPlus.Core.CalDav;

/// <summary>An account on an external CalDAV server (<c>caldav_connections</c>, ical-caldav.md §4), private to the user who connected it.</summary>
public sealed class CalDavConnection
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 2000;
    public const int UsernameMaxLength = 320;
    public const int PasswordMaxLength = 500;
    public const int ProtectedPasswordMaxLength = 4000;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The address the user entered.</summary>
    public string ServerUrl { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    /// <summary>The password, encrypted with ASP.NET Core Data Protection: never returned, logged or audited.</summary>
    public string ProtectedPassword { get; set; } = string.Empty;

    /// <summary>The server refused the sign-in: nothing is synced until the user enters a new password.</summary>
    public bool NeedsReconnect { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public List<CalDavLink> Links { get; } = [];
}

/// <summary>How a remote calendar is used.</summary>
public enum CalDavLinkMode : short
{
    /// <summary>Changes go both ways.</summary>
    TwoWay = 0,

    /// <summary>Remote changes are copied into the local calendar, nothing is written to the server.</summary>
    PullOnly = 1,

    /// <summary>Never copied: queried and written on demand only (booking pages), so the server keeps the only copy.</summary>
    LiveOnly = 2,
}

/// <summary>A calendar of a connected account that is synced with a local calendar or used live (<c>caldav_links</c>).</summary>
public sealed class CalDavLink
{
    public const int NameMaxLength = 200;
    public const int CTagMaxLength = 500;
    public const int ErrorMaxLength = 50;

    public Guid Id { get; set; }

    public Guid ConnectionId { get; set; }

    public CalDavConnection? Connection { get; set; }

    /// <summary>The remote calendar's address.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Its name when it was linked.</summary>
    public string Name { get; set; } = string.Empty;

    public CalDavLinkMode Mode { get; set; }

    /// <summary>The synced local calendar; null exactly for <see cref="CalDavLinkMode.LiveOnly"/>.</summary>
    public Guid? CalendarId { get; set; }

    /// <summary>
    /// Also send events that have permissions of their own. Off by default: whoever sees the calendar on the other
    /// server sees everything in it.
    /// </summary>
    public bool SendRestricted { get; set; }

    /// <summary>The remote collection's version at the last complete listing; null = list again.</summary>
    public string? CTag { get; set; }

    /// <summary>When the remote events were last listed whether or not the ctag had changed (some servers' ctags are unreliable).</summary>
    public Instant? LastListedAt { get; set; }

    /// <summary>Local changes up to this <c>calendar_changes</c> row are sent; null = everything is still to be compared.</summary>
    public long? SentSeq { get; set; }

    public Instant NextRunAt { get; set; }

    public Instant? LastRunAt { get; set; }

    public Instant? LastSuccessAt { get; set; }

    /// <summary>Why the last run failed or stopped (stable code); null after a success.</summary>
    public string? LastError { get; set; }

    public int ConsecutiveFailures { get; set; }

    /// <summary>Events that disappeared remotely in suspicious number: deleted here only after the user confirms.</summary>
    public int PendingDeletions { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>One remote event of a synced link and its local counterpart (<c>caldav_linked_events</c>).</summary>
public sealed class CalDavLinkedEvent
{
    public const int HrefMaxLength = 1000;
    public const int ETagMaxLength = 500;
    public const int ReasonMaxLength = 50;

    public Guid Id { get; set; }

    public Guid LinkId { get; set; }

    /// <summary>Path of the remote resource.</summary>
    public string Href { get; set; } = string.Empty;

    /// <summary>The local event; null when the remote one cannot be represented here (<see cref="Skipped"/>).</summary>
    public Guid? EventId { get; set; }

    /// <summary>The remote version that was last compared, as listed; null = fetch it again.</summary>
    public string? ETag { get; set; }

    /// <summary>
    /// The local event, as iCalendar text, when both sides were last equal: what differs from it now was changed here.
    /// </summary>
    public string? Base { get; set; }

    /// <summary>Whether the event was created here and sent, as opposed to received.</summary>
    public bool SentFromHere { get; set; }

    /// <summary>Why the event is not synced (stable code); null when it is.</summary>
    public string? Skipped { get; set; }
}
