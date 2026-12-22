using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>
/// Freezes the calendars and groups of a billing owner that are over the plan's limits and unfreezes them when there
/// is room again (<see cref="FreezePolicy"/>, docs/product/plans.md "Downgrade"). Runs whenever the plan or the
/// number of resources changes, and daily for everyone (<see cref="PlanEnforcementJobHandler"/>), which covers the
/// end of the reverse trial and changed limits. The other limits need no such step: they only refuse growth.
/// </summary>
public sealed class PlanEnforcementService(
    IAppDbContext db,
    IEntitlementService entitlements,
    AccessFence fence,
    AclVersions aclVersions,
    IAuditLog audit,
    IClock clock,
    IOptions<BillingOptions> billing,
    IOptions<PlansOptions> plans)
{
    /// <summary>Applies the limits of <paramref name="billingOwnerId"/>; does nothing if they already are.</summary>
    /// <remarks>Call it outside of transactions: it locks rows, then the plan subject (<see cref="AccessFence"/>).</remarks>
    public async Task EnforceAsync(Guid billingOwnerId, CancellationToken cancellationToken = default)
    {
        // Nearly always there is nothing to do: find out without locking anything.
        var calendars = await CalendarsAsync(billingOwnerId, cancellationToken).ConfigureAwait(false);
        var groups = await GroupsAsync(billingOwnerId, cancellationToken).ConfigureAwait(false);
        if (IsApplied([.. calendars.Select(c => c.Candidate)]) && IsApplied(groups))
        {
            return;
        }

        await db.InTransactionAsync(async ct =>
        {
            await LockAsync(billingOwnerId, ct).ConfigureAwait(false);
            await ApplyCalendarsAsync(await CalendarsAsync(billingOwnerId, ct).ConfigureAwait(false), [], ct).ConfigureAwait(false);
            await ApplyGroupsAsync(billingOwnerId, await GroupsAsync(billingOwnerId, ct).ConfigureAwait(false), [], ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The owner chooses the calendars that stay active; remaining room goes to the others.</summary>
    /// <exception cref="AppException"><c>validation_failed</c> for a calendar the caller does not bill, <c>plan_limit_reached</c> for more than the plan allows.</exception>
    public Task ChooseCalendarsAsync(Guid billingOwnerId, IReadOnlyCollection<Guid> calendarIds, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await LockAsync(billingOwnerId, ct).ConfigureAwait(false);
            var calendars = await CalendarsAsync(billingOwnerId, ct).ConfigureAwait(false);
            await EnsureChoiceAsync(billingOwnerId, "calendarIds", PlanLimit.OwnedCalendars, [.. calendars.Select(c => c.Candidate)], calendarIds, ct).ConfigureAwait(false);
            await ApplyCalendarsAsync(calendars, calendarIds, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Like <see cref="ChooseCalendarsAsync"/> for the groups the caller bills.</summary>
    /// <exception cref="AppException"><c>validation_failed</c>, <c>plan_limit_reached</c>.</exception>
    public Task ChooseGroupsAsync(Guid billingOwnerId, IReadOnlyCollection<Guid> groupIds, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await LockAsync(billingOwnerId, ct).ConfigureAwait(false);
            var groups = await GroupsAsync(billingOwnerId, ct).ConfigureAwait(false);
            await EnsureChoiceAsync(billingOwnerId, "groupIds", PlanLimit.OwnedGroups, groups, groupIds, ct).ConfigureAwait(false);
            await ApplyGroupsAsync(billingOwnerId, groups, groupIds, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Billing owners who may need <see cref="EnforceAsync"/>: something is frozen, or they have more than the smallest plan allows.</summary>
    public async Task<IReadOnlyList<Guid>> FindCandidatesAsync(CancellationToken cancellationToken = default)
    {
        Plan[] possible = billing.Value.Provider == BillingProvider.None ? [Plan.SelfHost] : [Plan.Free, Plan.Pro, Plan.Team];
        var smallestCalendars = possible.Min(p => plans.Value.For(p).OwnedCalendars ?? int.MaxValue);
        var smallestGroups = possible.Min(p => plans.Value.For(p).OwnedGroups ?? int.MaxValue);

        var calendarOwners = await db.Calendars
            .Select(c => new { Owner = c.OwnerUserId ?? db.Groups.Where(g => g.Id == c.OwnerGroupId).Select(g => (Guid?)(g.OrganizationId ?? g.OwnerUserId)).FirstOrDefault(), Frozen = c.FrozenAt != null })
            .GroupBy(c => c.Owner)
            .Where(g => g.Count() > smallestCalendars || g.Any(c => c.Frozen))
            .Select(g => g.Key)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var groupOwners = await db.Groups
            .GroupBy(g => g.OrganizationId ?? g.OwnerUserId)
            .Where(g => g.Count() > smallestGroups || g.Any(x => x.FrozenAt != null))
            .Select(g => g.Key)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. calendarOwners.OfType<Guid>().Union(groupOwners).Order()];
    }

    /// <summary>
    /// Everything that may change, in the order of <see cref="AccessFence"/>: the calendars, the groups, their members
    /// (whose <c>acl_version</c> changes), then the plan subject, like creating a calendar and syncing a subscription.
    /// </summary>
    private async Task LockAsync(Guid billingOwnerId, CancellationToken cancellationToken)
    {
        var calendarIds = await db.CalendarsBilledTo(billingOwnerId).Select(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var groupIds = await db.Groups.BilledTo(billingOwnerId).Select(g => g.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var userIds = await db.GroupMembers.Where(m => groupIds.Contains(m.GroupId)).Select(m => m.UserId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        await fence.ForChangeAsync(calendarIds, groupIds, [.. userIds.Append(billingOwnerId).Distinct()], cancellationToken).ConfigureAwait(false);
        await db.LockAsync(billingOwnerId, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsApplied(List<FreezeCandidate> candidates) => Changes(candidates, []) is { Freeze.Count: 0, Unfreeze.Count: 0 };

    private async Task<List<OwnedCalendar>> CalendarsAsync(Guid billingOwnerId, CancellationToken cancellationToken)
    {
        var calendars = await db.CalendarsBilledTo(billingOwnerId).AsNoTracking()
            .Select(c => new { c.Id, c.OwnerGroupId, c.CreatedAt, Frozen = c.FrozenAt != null })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // A group's calendars can have another plan than the owner's own: its trial counts from the older of the two.
        var limits = new Dictionary<Guid, int?>();
        foreach (var groupId in calendars.Select(c => c.OwnerGroupId ?? Guid.Empty).Distinct())
        {
            var subject = groupId == Guid.Empty ? PlanSubject.User(billingOwnerId) : PlanSubject.Group(groupId, billingOwnerId);
            limits[groupId] = (await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Limits.OwnedCalendars;
        }

        return [.. calendars.Select(c => new OwnedCalendar(
            new FreezeCandidate(c.Id, c.CreatedAt, c.Frozen, limits[c.OwnerGroupId ?? Guid.Empty]),
            c.OwnerGroupId is { } groupId ? Principal.Group(groupId) : Principal.User(billingOwnerId)))];
    }

    private async Task<List<FreezeCandidate>> GroupsAsync(Guid billingOwnerId, CancellationToken cancellationToken)
    {
        var limit = (await entitlements.GetAsync(billingOwnerId, cancellationToken).ConfigureAwait(false)).Limits.OwnedGroups;
        return await db.Groups.AsNoTracking().BilledTo(billingOwnerId)
            .Select(g => new FreezeCandidate(g.Id, g.CreatedAt, g.FrozenAt != null, limit))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureChoiceAsync(Guid billingOwnerId, string field, PlanLimit limit, List<FreezeCandidate> candidates, IReadOnlyCollection<Guid> chosen, CancellationToken cancellationToken)
    {
        if (chosen.Except(candidates.Select(c => c.Id)).Any())
        {
            throw Validation.Failed(field, "Choose only what your plan governs: your own, and those of groups you are the billing owner of.");
        }

        var active = FreezePolicy.Active(candidates, chosen);
        if (candidates.FirstOrDefault(c => chosen.Contains(c.Id) && !active.Contains(c.Id)) is { Limit: { } max })
        {
            var plan = await entitlements.GetAsync(billingOwnerId, cancellationToken).ConfigureAwait(false);
            throw EntitlementErrors.LimitReached(plan, new PlanLimitExceeded(limit, max, candidates.Count));
        }
    }

    private async Task ApplyCalendarsAsync(List<OwnedCalendar> calendars, IReadOnlyCollection<Guid> chosen, CancellationToken cancellationToken)
    {
        var (freeze, unfreeze) = Changes([.. calendars.Select(c => c.Candidate)], chosen);
        if (freeze.Count + unfreeze.Count == 0)
        {
            return;
        }

        Instant? now = clock.Now();
        await db.Calendars.Where(c => freeze.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.FrozenAt, now), cancellationToken).ConfigureAwait(false);
        await db.Calendars.Where(c => unfreeze.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.FrozenAt, (Instant?)null), cancellationToken).ConfigureAwait(false);
        var changed = freeze.Concat(unfreeze).ToList();
        await aclVersions.BumpCalendarsAsync(changed, cancellationToken).ConfigureAwait(false);
        await aclVersions.BumpPrincipalsAsync([.. calendars.Where(c => changed.Contains(c.Candidate.Id)).Select(c => c.Owner).Distinct()], cancellationToken).ConfigureAwait(false);

        var subjects = await CalendarAudit.BillingSubjectsAsync(db, changed, cancellationToken).ConfigureAwait(false);
        foreach (var id in changed)
        {
            var frozen = freeze.Contains(id);
            audit.Record(frozen ? CalendarAuditActions.Frozen : CalendarAuditActions.Unfrozen, CalendarAuditActions.ResourceType, id.ToString(), new { Frozen = !frozen }, new { Frozen = frozen }, subjects[id]);
        }
    }

    private async Task ApplyGroupsAsync(Guid billingOwnerId, List<FreezeCandidate> groups, IReadOnlyCollection<Guid> chosen, CancellationToken cancellationToken)
    {
        var (freeze, unfreeze) = Changes(groups, chosen);
        if (freeze.Count + unfreeze.Count == 0)
        {
            return;
        }

        Instant? now = clock.Now();
        await db.Groups.Where(g => freeze.Contains(g.Id)).ExecuteUpdateAsync(s => s.SetProperty(g => g.FrozenAt, now), cancellationToken).ConfigureAwait(false);
        await db.Groups.Where(g => unfreeze.Contains(g.Id)).ExecuteUpdateAsync(s => s.SetProperty(g => g.FrozenAt, (Instant?)null), cancellationToken).ConfigureAwait(false);
        await aclVersions.BumpPrincipalsAsync([.. freeze.Concat(unfreeze).Select(id => Principal.Group(id))], cancellationToken).ConfigureAwait(false);
        foreach (var id in freeze.Concat(unfreeze))
        {
            var frozen = freeze.Contains(id);
            audit.Record(frozen ? GroupAuditActions.Frozen : GroupAuditActions.Unfrozen, GroupAuditActions.ResourceType, id.ToString(), new { Frozen = !frozen }, new { Frozen = frozen }, billingOwnerId);
        }
    }

    private static (List<Guid> Freeze, List<Guid> Unfreeze) Changes(List<FreezeCandidate> candidates, IReadOnlyCollection<Guid> chosen)
    {
        var active = FreezePolicy.Active(candidates, chosen);
        return (
            [.. candidates.Where(c => !c.IsFrozen && !active.Contains(c.Id)).Select(c => c.Id)],
            [.. candidates.Where(c => c.IsFrozen && active.Contains(c.Id)).Select(c => c.Id)]);
    }

    private sealed record OwnedCalendar(FreezeCandidate Candidate, Principal Owner);
}
