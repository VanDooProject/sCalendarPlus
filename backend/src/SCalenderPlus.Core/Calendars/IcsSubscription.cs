using NodaTime;

namespace SCalenderPlus.Core.Calendars;

/// <summary>
/// An external iCalendar URL a calendar subscribes to (<c>ics_subscriptions</c>, ical-caldav.md §2): the worker fetches
/// it every <see cref="IntervalMinutes"/> and keeps the events it imported up to date.
/// </summary>
public sealed class IcsSubscription
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 2000;
    public const int ValidatorMaxLength = 500;
    public const int ErrorMaxLength = 50;
    public const int MaxIntervalMinutes = 7 * 24 * 60;

    public Guid Id { get; set; }

    public Guid CalendarId { get; set; }

    /// <summary>Creator of the imported events; syncs run only while they can manage the calendar.</summary>
    public Guid CreatedBy { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Often a secret (private calendar addresses): never returned, logged or audited beyond its host.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Wanted interval; the plan's minimum applies on top when scheduling.</summary>
    public int IntervalMinutes { get; set; }

    /// <summary>False: paused by a manager or after lasting failures.</summary>
    public bool Enabled { get; set; }

    public Instant NextRunAt { get; set; }

    public Instant? LastRunAt { get; set; }

    public Instant? LastSuccessAt { get; set; }

    /// <summary>Why the last run failed (stable code); null after a success.</summary>
    public string? LastError { get; set; }

    public int ConsecutiveFailures { get; set; }

    /// <summary><c>ETag</c> of the last response, for conditional requests.</summary>
    public string? HttpEtag { get; set; }

    /// <summary><c>Last-Modified</c> of the last response, for conditional requests.</summary>
    public string? HttpLastModified { get; set; }

    /// <summary>SHA-256 of the last content applied: identical content is not processed again.</summary>
    public byte[]? ContentHash { get; set; }

    /// <summary>Events were missing in the last content; the next run must look again even if nothing changed.</summary>
    public bool HasMissingEvents { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    /// <summary>The next run must fetch and process the whole content.</summary>
    public void ForgetContent()
    {
        HttpEtag = null;
        HttpLastModified = null;
        ContentHash = null;
    }
}
