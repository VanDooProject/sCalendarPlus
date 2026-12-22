using NodaTime;

namespace SCalendarPlus.Core.Administration;

/// <summary>What a report complains about.</summary>
public enum AbuseReason
{
    Spam = 0,
    Phishing = 1,
    Illegal = 2,
    Other = 3,
}

public enum AbuseResolution
{
    /// <summary>Checked, nothing wrong.</summary>
    Dismissed = 0,

    /// <summary>The share link was revoked, the booking page switched off for good.</summary>
    TakenDown = 1,
}

/// <summary>
/// A report about a public share link or a booking page (<c>abuse_reports</c>, data-model.md §8); exactly one of
/// <see cref="ShareLinkId"/> and <see cref="BookingPageId"/> is set. Holds the link's id, never its secret. <see cref="Details"/> and <see cref="ReporterEmail"/> are deleted when the report is resolved.
/// </summary>
public sealed class AbuseReport
{
    public const int DetailsMaxLength = 2000;
    public const int EmailMaxLength = 256;
    public const int NoteMaxLength = 1000;

    public Guid Id { get; set; }

    public Guid? ShareLinkId { get; set; }

    public Guid? BookingPageId { get; set; }

    public AbuseReason Reason { get; set; }

    public string? Details { get; set; }

    /// <summary>Where the reporter wants an answer; optional.</summary>
    public string? ReporterEmail { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant? ResolvedAt { get; set; }

    /// <summary>The admin who resolved it (no FK, kept as tombstone).</summary>
    public Guid? ResolvedBy { get; set; }

    public AbuseResolution? Resolution { get; set; }

    /// <summary>Why, for the statement to the creator.</summary>
    public string? Note { get; set; }
}
