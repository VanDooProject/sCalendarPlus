using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.WebImport;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Calendars;

/// <summary>
/// Calendar rules of the group lifecycle (issue #43, docs/architecture/permissions.md §4.6, data-model.md §2),
/// called by the group use cases inside their transaction.
/// </summary>
public sealed class CalendarGroupLifecycle(IAppDbContext db, AccessFence fence, EventQueryService events, AclVersions aclVersions, IAuditLog audit, EventShareRevocation shares)
{
    /// <summary>
    /// First step of deleting a group: holds off event writes and access changes that depend on it or on its members
    /// (<see cref="AccessFence"/>) until the commit.
    /// </summary>
    public async Task LockForDeletionAsync(Guid? actorId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var granted = await fence.CalendarsOfGroupAsync(groupId, cancellationToken).ConfigureAwait(false);
        var shared = await events.CalendarsWithOverridesForAsync(groupId, cancellationToken).ConfigureAwait(false);
        await fence.ForChangeAsync([.. granted, .. shared], [groupId], [], cancellationToken).ConfigureAwait(false);

        // Joining and leaving update the group row, so the member list is stable now.
        var members = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId).Select(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        await fence.ForChangeAsync([], [], actorId is { } actor ? [actor, .. members] : members, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Before a group is deleted: refuses while the group owns calendars (<c>409 group_has_calendars</c>; the
    /// <c>calendars.owner_group_id</c> FK is <c>RESTRICT</c>, so the rule also holds in the database), then removes
    /// every grant naming the group, bumping the affected calendars' <c>acl_version</c> and auditing each removal
    /// on its calendar, and every event override naming the group (<see cref="EventShareRevocation.RemoveGroupOverridesAsync"/>:
    /// <c>has_overrides</c>, sync log, calendar <c>acl_version</c>, audited per event). The members'
    /// <c>users.acl_version</c> is bumped by the group use case; their individual shares on the calendars they lose
    /// follow through the membership observer.
    /// </summary>
    public async Task OnGroupDeletingAsync(Guid groupId, CancellationToken cancellationToken = default)
    {
        var owned = await db.Calendars.CountAsync(c => c.OwnerGroupId == groupId, cancellationToken).ConfigureAwait(false);
        if (owned > 0)
        {
            throw CalendarErrors.GroupHasCalendars(owned);
        }

        var grants = await db.CalendarGrants
            .Where(g => g.PrincipalType == PrincipalType.Group && g.PrincipalId == groupId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (grants.Count > 0)
        {
            var calendarIds = grants.Select(g => g.CalendarId).Distinct().ToList();
            var subjects = await CalendarAudit.BillingSubjectsAsync(db, calendarIds, cancellationToken).ConfigureAwait(false);
            await aclVersions.BumpCalendarsAsync(calendarIds, cancellationToken).ConfigureAwait(false);

            foreach (var grant in grants)
            {
                audit.Record(
                    CalendarAuditActions.GrantRemovedWithGroup,
                    CalendarAuditActions.ResourceType,
                    grant.CalendarId.ToString(),
                    CalendarGrantService.State(grant),
                    null,
                    subjects.TryGetValue(grant.CalendarId, out var subject) ? subject : (Guid?)null);
            }

            db.CalendarGrants.RemoveRange(grants);
        }

        var approvers = await db.ImportApprovers
            .Where(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == groupId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var approver in approvers)
        {
            audit.Record(ImportAuditActions.ApproverRemovedWithGroup, ImportAuditActions.ResourceType, approver.SourceId.ToString(), approver.Principal.ToString(), null);
        }

        db.ImportApprovers.RemoveRange(approvers);
        await shares.RemoveGroupOverridesAsync(groupId, cancellationToken).ConfigureAwait(false);
    }
}
