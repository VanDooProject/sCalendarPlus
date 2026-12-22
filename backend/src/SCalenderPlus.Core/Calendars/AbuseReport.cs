using NodaTime;

namespace SCalenderPlus.Core.Calendars;

/// <summary>Why a visitor reports an embedded calendar.</summary>
public enum AbuseReason
{
    Spam,
    Phishing,
    Illegal,
    Other,
}

/// <summary>
/// A visitor's report about an embedded calendar (<c>abuse_reports</c>, data-model.md §3), for the operator of the
/// instance; the calendar's managers never see it. Without foreign keys: it outlives the link and the calendar.
/// </summary>
public sealed class AbuseReport
{
    public const int MessageMaxLength = 2000;
    public const int ContactEmailMaxLength = 254;

    public Guid Id { get; set; }

    public Guid ShareLinkId { get; set; }

    public Guid CalendarId { get; set; }

    public AbuseReason Reason { get; set; }

    public string? Message { get; set; }

    /// <summary>Where the operator may ask back; null = anonymous report.</summary>
    public string? ContactEmail { get; set; }

    public Instant CreatedAt { get; set; }

    /// <summary>Set by the operator when dealt with.</summary>
    public Instant? ResolvedAt { get; set; }
}
