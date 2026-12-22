using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.WebImport;

namespace SCalenderPlus.Application.WebImport;

/// <summary>
/// Writes an approved (or sure) entry into the calendar: the only place where imports change events. Stages only;
/// the caller holds the source's lock, has checked the approver, and saves.
/// </summary>
public sealed class ImportPublisher(IAppDbContext db, EventQueryService queries, EventWriter writer, IAuditLog audit, IClock clock)
{
    /// <param name="item">The entry's item; null for new entries.</param>
    /// <returns>The id of the event written.</returns>
    /// <exception cref="Errors.AppException"><c>conflict</c>: the event was deleted meanwhile.</exception>
    public async Task<Guid> PublishAsync(WebImportSource source, Calendar calendar, ImportCandidate change, ImportItem? item, Guid billingOwnerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(change);
        if (item is null)
        {
            return Create(source, calendar, change, billingOwnerId);
        }

        var ev = (await queries.ForLifecycleAsync([item.EventId], [calendar.Id], cancellationToken).ConfigureAwait(false)).SingleOrDefault(e => !e.IsDeleted)
            ?? throw ImportErrors.EventGone();
        var before = EventAudit.State(ev);
        Write(ev, change.Proposed, ev.IsSeries ? change.Fields & ~ImportFields.Times : change.Fields);
        item.Applied = change.Original;
        var after = EventAudit.State(ev);
        if (after != before)
        {
            if (before.Times != after.Times || before.Status != after.Status)
            {
                ev.Sequence++;
            }

            ev.UpdatedAt = clock.Now();
            await writer.ChangedAsync(ev, cancellationToken).ConfigureAwait(false);
            audit.Record(EventAuditActions.Updated, EventAuditActions.ResourceType, ev.Id.ToString(), before, after, billingOwnerId);
        }

        return ev.Id;
    }

    private Guid Create(WebImportSource source, Calendar calendar, ImportCandidate change, Guid billingOwnerId)
    {
        var now = clock.Now();
        var ev = new Event { Id = Guid.CreateVersion7(), CalendarId = calendar.Id, CreatorUserId = source.CreatedBy, CreatedAt = now, UpdatedAt = now };
        ev.Uid = Event.NativeUid(ev.Id);
        Write(ev, change.Proposed, ImportFields.All);
        writer.Add(ev);
        db.ImportItems.Add(new ImportItem { Id = Guid.CreateVersion7(), SourceId = source.Id, Key = change.Key, EventId = ev.Id, Applied = change.Original });
        audit.Record(EventAuditActions.Created, EventAuditActions.ResourceType, ev.Id.ToString(), null, EventAudit.State(ev), billingOwnerId);
        return ev.Id;
    }

    private static void Write(Event ev, ImportedEvent content, ImportFields fields)
    {
        if (fields.HasFlag(ImportFields.Times))
        {
            ev.SetTimes(content.ToTimes() ?? throw new InvalidOperationException("A stored import entry has invalid times."));
        }

        ev.Title = fields.HasFlag(ImportFields.Title) ? content.Title : ev.Title;
        ev.Location = fields.HasFlag(ImportFields.Location) ? content.Location : ev.Location;
        ev.Description = fields.HasFlag(ImportFields.Description) ? content.Description : ev.Description;
        ev.Url = fields.HasFlag(ImportFields.Url) ? content.Url : ev.Url;
        ev.Status = fields.HasFlag(ImportFields.Status) ? content.Status : ev.Status;
    }
}
