using NodaTime;
using SCalendarPlus.Application.Common;

namespace SCalendarPlus.Application.Auditing;

/// <summary>A stored audit event as the history shows it (never the IP address and user agent).</summary>
/// <param name="Before">JSON, secrets redacted.</param>
public sealed record AuditEntry(Guid Id, Instant At, string ActorKind, Guid? ActorUserId, string ResourceType, string ResourceId, string Action, string? Before, string? After);

/// <summary>What to read: one resource, optionally with the events of a calendar.</summary>
/// <param name="Since">Older entries are left out (null: no limit).</param>
/// <param name="EventIds">Also the entries of these events (a query of the same unit of work).</param>
public sealed record AuditFilter(string ResourceType, Guid ResourceId, Instant? Since, IQueryable<Guid>? EventIds = null);

/// <summary>Reads and trims <c>audit_events</c>. No permission checks: only <see cref="AuditHistoryService"/> and the retention job use it.</summary>
public interface IAuditStore
{
    /// <summary>
    /// Newest first. An event's entries from before its last move to another calendar are left out: the people of the
    /// new calendar must not learn what it said in the old one.
    /// </summary>
    Task<Page<AuditEntry>> ListAsync(AuditFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears what the entries of an event say about its content, for personal data that must be gone at once; who,
    /// what and when stay, and so do changes of its permissions. Runs at once, in the current transaction.
    /// </summary>
    Task ForgetEventContentAsync(Guid eventId, CancellationToken cancellationToken = default);

    /// <summary>Billing subjects with history entries older than <paramref name="before"/>.</summary>
    Task<IReadOnlyList<Guid>> SubjectsWithHistoryBeforeAsync(Instant before, CancellationToken cancellationToken = default);

    /// <summary>Deletes the subject's history entries (calendars, events, groups) older than <paramref name="before"/>, in batches.</summary>
    Task<int> DeleteHistoryAsync(Guid subjectId, Instant before, CancellationToken cancellationToken = default);

    /// <summary>Deletes everything else (accounts, sign-ins, billing) older than <paramref name="before"/>, in batches.</summary>
    Task<int> DeleteOtherAsync(Instant before, CancellationToken cancellationToken = default);
}
