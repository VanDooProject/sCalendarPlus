using System.ComponentModel.DataAnnotations;

namespace SCalendarPlus.Infrastructure.Retention;

/// <summary>
/// How many days data is kept that no longer serves its purpose (<c>Retention__*</c>, worker only;
/// docs/architecture/data-model.md §11). <c>0</c> switches a rule off: the data is then kept.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";
    public const int MaxDays = 3650;

    /// <summary>User agent (browser) of audit events.</summary>
    [Range(0, MaxDays)]
    public int AuditUserAgentDays { get; set; } = 90;

    /// <summary>Contents of events and profiles in audit events (what was changed; who, what and when stays).</summary>
    [Range(0, MaxDays)]
    public int AuditContentDays { get; set; } = 90;

    /// <summary>Events after they were deleted.</summary>
    [Range(0, MaxDays)]
    public int DeletedEventDays { get; set; } = 90;

    /// <summary>Group invites after they expired or were revoked.</summary>
    [Range(0, MaxDays)]
    public int InviteDays { get; set; } = 30;

    /// <summary>Jobs that failed for good, with their payload (e.g. an email that could not be delivered).</summary>
    [Range(0, MaxDays)]
    public int FailedJobDays { get; set; } = 14;

    /// <summary>The record of final deletions (ids only). Must be longer than the oldest backup, or a restore brings deleted data back.</summary>
    [Range(0, MaxDays)]
    public int ErasureDays { get; set; } = 210;
}
