using NodaTime;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Core.WebImport;

/// <summary>When entries of a source need an approver (stored as <c>smallint</c>).</summary>
public enum ImportApproval : short
{
    /// <summary>Every entry waits for an approver (default).</summary>
    Always = 0,

    /// <summary>
    /// Only entries the import is unsure about wait: low confidence, possible duplicates, conflicts with local edits,
    /// entries that vanished from the page, and runs with an unusual number of entries.
    /// </summary>
    WhenUnsure = 1,
}

/// <summary>
/// A web page whose events are imported into a calendar on a schedule (<c>web_import_sources</c>,
/// docs/architecture/llm-import.md §2). Configured by calendar managers.
/// </summary>
public sealed class WebImportSource
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 2000;
    public const int HintsMaxLength = 500;
    public const int ETagMaxLength = 500;
    public const int MaxApprovers = 25;

    /// <summary>After this many failed runs in a row the source is paused (<see cref="PausedTooManyFailures"/>).</summary>
    public const int MaxConsecutiveFailures = 5;

    public const string PausedByUser = "user";
    public const string PausedTooManyFailures = "too_many_failures";
    public const string PausedCreatorLostAccess = "creator_lost_access";

    public Guid Id { get; set; }

    public Guid CalendarId { get; set; }

    /// <summary>The manager who set it up; must keep <c>manage</c> on the calendar, else the source pauses. No FK (tombstone).</summary>
    public Guid CreatedBy { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>Hours between scheduled runs.</summary>
    public int IntervalHours { get; set; }

    /// <summary>IANA zone of times on the page that name none.</summary>
    public string TimeZone { get; set; } = string.Empty;

    /// <summary>Free-text filter for the extraction, e.g. "only home games".</summary>
    public string? Hints { get; set; }

    public ImportApproval Approval { get; set; }

    /// <summary>Why the source does not run (one of the <c>Paused…</c> values); null = active.</summary>
    public string? PausedReason { get; set; }

    public Instant? NextRunAt { get; set; }

    /// <summary>
    /// Identifies the currently planned run: an <c>import.run</c> job carrying another id is obsolete and does nothing
    /// (rescheduled, paused, or delivered twice).
    /// </summary>
    public Guid ScheduleId { get; set; }

    /// <summary>SHA-256 (hex) of the extracted text (and hints) of the last successful run: unchanged pages cost nothing.</summary>
    public string? LastContentHash { get; set; }

    public string? HttpETag { get; set; }

    public Instant? HttpLastModified { get; set; }

    public int ConsecutiveFailures { get; set; }

    /// <summary>When the creator confirmed that they may import this page.</summary>
    public Instant TermsAcceptedAt { get; set; }

    /// <summary>Who approves entries besides the calendar's managers; empty = only the managers.</summary>
    public List<ImportApprover> Approvers { get; set; } = [];

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    public bool IsPaused => PausedReason is not null;

    /// <summary>
    /// Whether <paramref name="principal"/>, whose level on the source's calendar is <paramref name="calendarLevel"/>,
    /// may approve its entries: calendar managers always, named approvers while they can read the calendar.
    /// </summary>
    public bool CanApprove(PrincipalContext principal, CalendarLevel calendarLevel)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return calendarLevel >= CalendarLevel.Manage
            || (calendarLevel >= CalendarLevel.Read && Approvers.Any(a => a.Matches(principal)));
    }
}

/// <summary>An approver of a source (<c>web_import_approvers</c>): a user, or the members of a group with at least a role.</summary>
public sealed class ImportApprover
{
    public Guid Id { get; set; }

    public Guid SourceId { get; set; }

    /// <summary><see cref="PrincipalType.User"/> or <see cref="PrincipalType.Group"/>.</summary>
    public PrincipalType PrincipalType { get; set; }

    /// <summary>User or group id (no FK: polymorphic; removed with the group).</summary>
    public Guid PrincipalId { get; set; }

    /// <summary>Lowest matching role of groups; null for users.</summary>
    public GroupRole? MinRole { get; set; }

    /// <summary>Whether they are told about new entries (they can approve either way).</summary>
    public bool Notify { get; set; } = true;

    public Principal Principal => Principal.Create(PrincipalType, PrincipalId, MinRole);

    public bool Matches(PrincipalContext principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return PrincipalType == PrincipalType.User
            ? principal.UserId == PrincipalId
            : principal.Groups.TryGetValue(PrincipalId, out var role) && role >= (MinRole ?? GroupRole.Viewer);
    }

    public static ImportApprover For(Guid sourceId, Principal principal, bool notify)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Type is not (PrincipalType.User or PrincipalType.Group))
        {
            throw new ArgumentException("Approvers are users or groups.", nameof(principal));
        }

        return new ImportApprover
        {
            Id = Guid.CreateVersion7(),
            SourceId = sourceId,
            PrincipalType = principal.Type,
            PrincipalId = principal.Id!.Value,
            MinRole = principal.MinRole,
            Notify = notify,
        };
    }
}
