using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Organizations;

namespace SCalenderPlus.Application.Organizations;

/// <summary>
/// The organizations of an account that is purged (<see cref="Accounts.AccountPurgeService"/>), inside its
/// transaction: one it is alone in is deleted and its subscriptions are cancelled (its groups are billed to their
/// billing owners again; the daily job applies the limits); otherwise the membership ends and, as the last owner,
/// the longest-standing member of the highest role becomes owner.
/// </summary>
public sealed class OrganizationAccountPurge(IAppDbContext db, IAuditLog audit, IJobScheduler jobs, IClock clock)
{
    public async Task LeaveAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var ids = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.OrganizationId).Order().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
        {
            await db.LockAsync(id, cancellationToken).ConfigureAwait(false); // like every change of an organization
            var members = await db.OrganizationMembers.Where(m => m.OrganizationId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (members.SingleOrDefault(m => m.UserId == userId) is not { } leaving)
            {
                continue; // removed meanwhile
            }

            if (members.Count == 1)
            {
                await DeleteAsync(id, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (members.All(m => m.UserId == userId || m.Role != OrganizationRole.Owner))
            {
                var successor = members.Where(m => m.UserId != userId).OrderByDescending(m => m.Role).ThenBy(m => m.JoinedAt).ThenBy(m => m.UserId).First();
                Record(OrganizationAuditActions.MemberRoleChanged, id, State(successor), new { successor.UserId, Role = OrganizationRoles.Format(OrganizationRole.Owner), Reason = "account_deleted" });
                successor.Role = OrganizationRole.Owner;
            }

            db.OrganizationMembers.Remove(leaving);
            Record(OrganizationAuditActions.MemberRemoved, id, State(leaving), new { Reason = "account_deleted" });
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var organization = await db.Organizations.SingleAsync(o => o.Id == id, cancellationToken).ConfigureAwait(false);
        foreach (var group in await db.Groups.Where(g => g.OrganizationId == id).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            group.OrganizationId = null;
            group.UpdatedAt = clock.Now();
            audit.Record(GroupAuditActions.OrganizationChanged, GroupAuditActions.ResourceType, group.Id.ToString(), new { Organization = organization.Name }, new { Organization = (string?)null }, group.BillingSubjectId);
        }

        if (await db.BillingCustomers.AnyAsync(c => c.SubjectType == BillingSubjectType.Organization && c.SubjectId == id, cancellationToken).ConfigureAwait(false))
        {
            jobs.Enqueue(BillingCancelJobHandler.JobType, new BillingCancelPayload(BillingSubjectType.Organization, id));
        }

        await db.RemoveGrantsOfAsync(id, cancellationToken).ConfigureAwait(false);
        Record(OrganizationAuditActions.Deleted, id, new { organization.Name }, new { Reason = "account_deleted" });
        db.Organizations.Remove(organization);
    }

    private void Record(string action, Guid organizationId, object? before, object? after) =>
        audit.Record(action, OrganizationAuditActions.ResourceType, organizationId.ToString(), before, after, organizationId);

    private static object State(OrganizationMember member) => new { member.UserId, Role = OrganizationRoles.Format(member.Role) };
}
