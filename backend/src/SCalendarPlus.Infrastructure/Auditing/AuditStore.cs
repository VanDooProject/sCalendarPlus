using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Auditing;

internal sealed class AuditStore(AppDbContext db) : IAuditStore
{
    private const int DeleteBatch = 5000;

    /// <summary>Resources whose entries are the history the plans sell; the rest is the account log.</summary>
    private static readonly string[] _historyTypes = [CalendarAuditActions.ResourceType, EventAuditActions.ResourceType, GroupAuditActions.ResourceType];

    public async Task<Page<AuditEntry>> ListAsync(AuditFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var resourceId = filter.ResourceId.ToString();
        var entries = Visible(Rows.Where(e => e.ResourceType == filter.ResourceType && e.ResourceId == resourceId), filter.Since, page.After);
        if (filter.EventIds is { } eventIds)
        {
            // Two branches instead of an OR, so both use the (resource_type, resource_id, at) index.
            var ofEvents = eventIds.SelectMany(id => Rows.Where(e => e.ResourceType == EventAuditActions.ResourceType && e.ResourceId == id.ToString()));
            entries = entries.Concat(Visible(ofEvents, filter.Since, page.After));
        }

        // UUIDv7 ids are in the order of time.
        var rows = await entries.OrderByDescending(e => e.Id).Take(page.Limit + 1)
            .Select(e => new AuditEntry(e.Id, e.At, e.ActorKind, e.ActorUserId, e.ResourceType, e.ResourceId, e.Action, e.Before, e.After))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return page.ToPage(rows, r => r.Id);
    }

    public Task ForgetEventContentAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        var id = eventId.ToString();
        return db.Set<AuditEvent>()
            .Where(e => e.ResourceType == EventAuditActions.ResourceType && e.ResourceId == id && !e.Action.StartsWith("event.overrides."))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Before, (string?)null).SetProperty(e => e.After, (string?)null), cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> SubjectsWithHistoryBeforeAsync(Instant before, CancellationToken cancellationToken = default) =>
        await Rows.Where(e => e.SubjectId != null && e.At < before && _historyTypes.Contains(e.ResourceType))
            .Select(e => e.SubjectId!.Value).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<int> DeleteHistoryAsync(Guid subjectId, Instant before, CancellationToken cancellationToken = default) =>
        DeleteAsync(Rows.Where(e => e.SubjectId == subjectId && e.At < before && _historyTypes.Contains(e.ResourceType)), cancellationToken);

    public Task<int> DeleteOtherAsync(Instant before, CancellationToken cancellationToken = default) =>
        DeleteAsync(Rows.Where(e => e.At < before && (e.SubjectId == null || !_historyTypes.Contains(e.ResourceType))), cancellationToken);

    private IQueryable<AuditEvent> Rows => db.Set<AuditEvent>().AsNoTracking();

    private IQueryable<AuditEvent> Visible(IQueryable<AuditEvent> entries, Instant? since, Guid? after)
    {
        if (since is { } from)
        {
            entries = entries.Where(e => e.At >= from);
        }

        if (after is { } id)
        {
            entries = entries.Where(e => e.Id < id);
        }

        return entries.Where(e => !Rows.Any(m => m.ResourceType == e.ResourceType && m.ResourceId == e.ResourceId && m.Action == EventAuditActions.Moved && m.At > e.At));
    }

    /// <summary>In batches, so no statement holds many row locks or writes a huge amount of WAL at once.</summary>
    private static async Task<int> DeleteAsync(IQueryable<AuditEvent> doomed, CancellationToken cancellationToken)
    {
        var total = 0;
        int deleted;
        do
        {
            deleted = await doomed.OrderBy(e => e.At).Take(DeleteBatch).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            total += deleted;
        }
        while (deleted == DeleteBatch);
        return total;
    }
}
