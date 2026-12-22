using NodaTime;

namespace SCalendarPlus.Core.Users;

/// <summary>State of a <see cref="DataExport"/>, stored as <c>smallint</c>.</summary>
public enum DataExportStatus : short
{
    Pending = 0,
    Ready = 1,
    Failed = 2,
}

/// <summary>
/// The personal data export of a user (<c>data_exports</c>, data-model.md §5; GDPR Art. 15 and 20): requested in
/// the app, built by the worker, downloadable until <see cref="ExpiresAt"/> and then deleted. One per user: a new
/// request replaces the previous one.
/// </summary>
public sealed class DataExport
{
    /// <summary>How long a finished export can be downloaded.</summary>
    public static readonly Duration Lifetime = Duration.FromDays(7);

    /// <summary>A pending export older than this counts as lost: a new request replaces it.</summary>
    public static readonly Duration PendingTimeout = Duration.FromHours(24);

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public DataExportStatus Status { get; set; }

    public Instant RequestedAt { get; set; }

    /// <summary>When the worker finished or gave up; null while pending.</summary>
    public Instant? CompletedAt { get; set; }

    /// <summary>Set when ready.</summary>
    public Instant? ExpiresAt { get; set; }

    /// <summary>The zip; null unless ready.</summary>
    public byte[]? Content { get; set; }

    /// <summary>Length of <see cref="Content"/> in bytes.</summary>
    public long? Size { get; set; }
}
