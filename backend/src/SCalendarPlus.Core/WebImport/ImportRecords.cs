using NodaTime;

namespace SCalendarPlus.Core.WebImport;

public enum ImportRunStatus : short
{
    Succeeded = 0,

    /// <summary>The page did not change since the last successful run.</summary>
    Unchanged = 1,

    Failed = 2,
}

/// <summary>How a run obtained the events.</summary>
public enum ImportPath : short
{
    None = 0,

    /// <summary>schema.org events embedded in the page (no language model).</summary>
    JsonLd = 1,

    /// <summary>Extracted by a language model.</summary>
    Llm = 2,
}

/// <summary>One run of a source (<c>web_import_runs</c>): the log shown to managers and the base of the monthly quota.</summary>
public sealed class ImportRun
{
    public const int ErrorMaxLength = 500;

    public Guid Id { get; set; }

    /// <summary>Null after the source was deleted: the row still counts against the monthly quota.</summary>
    public Guid? SourceId { get; set; }

    /// <summary>The plan subject of the calendar at the time of the run.</summary>
    public Guid BillingOwnerId { get; set; }

    public Instant StartedAt { get; set; }

    public Instant FinishedAt { get; set; }

    public ImportRunStatus Status { get; set; }

    public ImportPath Path { get; set; }

    /// <summary>Stable error code of a failed run (<c>Application.WebImport.ImportRunErrors</c>).</summary>
    public string? Error { get; set; }

    /// <summary>Entries found on the page.</summary>
    public int Found { get; set; }

    /// <summary>Entries that wait for approval since this run.</summary>
    public int Pending { get; set; }

    /// <summary>Entries published without approval.</summary>
    public int Published { get; set; }

    /// <summary>Entries dropped as unusable (no date, past, too far ahead, over the limit).</summary>
    public int Skipped { get; set; }

    /// <summary>The page lists more entries than the run read.</summary>
    public bool Incomplete { get; set; }

    public string? Model { get; set; }

    public int? PromptVersion { get; set; }

    public long TokensIn { get; set; }

    public long TokensOut { get; set; }
}

/// <summary>
/// The link between an entry of a page and the event made from it (<c>web_import_items</c>): makes repeated runs
/// idempotent and shows which fields people changed since (<see cref="Applied"/> differs from the event).
/// </summary>
public sealed class ImportItem
{
    public Guid Id { get; set; }

    public Guid SourceId { get; set; }

    /// <summary>Stable key of the entry within its source (hex SHA-256).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The event (no FK: events are soft-deleted; a deleted event is never imported again).</summary>
    public Guid EventId { get; set; }

    /// <summary>The page's version last applied to the event.</summary>
    public ImportedEvent Applied { get; set; } = null!;

    /// <summary>Successful, complete runs in a row that did not list the entry.</summary>
    public int MissedRuns { get; set; }

    public uint Version { get; set; }
}

public enum ImportAction : short
{
    Create = 0,

    /// <summary>The page changed <see cref="ImportCandidate.Fields"/> of an imported event.</summary>
    Update = 1,

    /// <summary>The page no longer lists the event.</summary>
    Cancel = 2,
}

public enum ImportCandidateState : short
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,

    /// <summary>Published without an approver.</summary>
    Published = 3,

    /// <summary>No longer relevant: replaced by a later run, or the date has passed.</summary>
    Obsolete = 4,
}

/// <summary>A proposed change of the calendar, waiting for or decided by an approver (<c>web_import_candidates</c>).</summary>
public sealed class ImportCandidate
{
    public Guid Id { get; set; }

    public Guid SourceId { get; set; }

    /// <summary>The run that last proposed it.</summary>
    public Guid RunId { get; set; }

    public string Key { get; set; } = string.Empty;

    public ImportAction Action { get; set; }

    /// <summary>What will be written; approvers may edit it before accepting.</summary>
    public ImportedEvent Proposed { get; set; } = null!;

    /// <summary>What the page says (unedited): later runs compare against it.</summary>
    public ImportedEvent Original { get; set; } = null!;

    /// <summary>The fields an update writes (all of them for new events).</summary>
    public ImportFields Fields { get; set; }

    /// <summary>0 … 1; 1 for structured data.</summary>
    public double Confidence { get; set; }

    /// <summary>The event to change; for accepted entries the event created from it.</summary>
    public Guid? EventId { get; set; }

    /// <summary>An event of the calendar that looks like the same one.</summary>
    public Guid? DuplicateOfEventId { get; set; }

    public ImportCandidateState State { get; set; }

    public Guid? ReviewedBy { get; set; }

    public Instant? ReviewedAt { get; set; }

    /// <summary>End of <see cref="Proposed"/>: past entries leave the queue.</summary>
    public Instant EndsAt { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public uint Version { get; set; }
}
