using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Calendars;

/// <summary>A new owner for a calendar.</summary>
/// <param name="GroupId">The receiving group; null = the caller takes the calendar over.</param>
/// <param name="RoleDefaults">Receiving group only; default <c>admin → manage, member → contribute, viewer → read</c>.</param>
/// <param name="KeepGroupAccess">Group calendars: the former group's roles keep their level through grants.</param>
/// <param name="AcceptFreeze">Go ahead even when the calendar is over the new owner's plan limit and gets frozen.</param>
public sealed record CalendarTransfer(Guid? GroupId, RoleDefaultChanges? RoleDefaults = null, bool KeepGroupAccess = true, bool AcceptFreeze = false);

/// <summary>
/// Hands a calendar over between users and groups (docs/architecture/permissions.md §4.6). Only level <c>owner</c>
/// may, and only to a group the actor administers or to themselves: nobody gets a calendar, and its use of their
/// plan, pushed on them by a stranger. The new owner's plan applies at once: without a free calendar slot the
/// transfer needs <see cref="CalendarTransfer.AcceptFreeze"/> and freezes this calendar (never one the new owner
/// already had); with one, a frozen calendar thaws. More people who can edit than the plan allows refuse it. Grants, events and their overrides stay; those of the new
/// owner become redundant and go. People who lose level lose their individual event shares, like with grants.
/// </summary>
public sealed class CalendarTransferService(
    IAppDbContext db,
    CalendarAccessLoader access,
    AclVersions aclVersions,
    EventShareRevocation shares,
    IAuditLog audit,
    IEntitlementService entitlements,
    PlanEnforcementService enforcement,
    AudienceService audience,
    IClock clock)
{
    /// <param name="precondition">Checks If-Match against the current state (after authorization); throws to refuse.</param>
    public async Task<CalendarView> TransferAsync(
        Guid actorId,
        Guid calendarId,
        CalendarTransfer transfer,
        Action<CalendarView>? precondition = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        var (view, formerSubject) = await db.InTransactionAsync(ct => TransferInTransactionAsync(actorId, calendarId, transfer, precondition, ct), cancellationToken).ConfigureAwait(false);
        await enforcement.EnforceAsync(formerSubject, cancellationToken).ConfigureAwait(false); // there may be room for a frozen calendar now
        return view;
    }

    private async Task<(CalendarView View, Guid FormerSubject)> TransferInTransactionAsync(Guid actorId, Guid calendarId, CalendarTransfer transfer, Action<CalendarView>? precondition, CancellationToken cancellationToken)
    {
        var loaded = await access.RequireAsync(actorId, calendarId, CalendarAction.Transfer, forUpdate: true, cancellationToken).ConfigureAwait(false);
        var calendar = loaded.Calendar;
        precondition?.Invoke(new CalendarView(calendar, loaded.Level));

        var formerOwner = calendar.Owner;
        var formerSubject = await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var before = State(calendar);
        var formerDefaults = calendar.RoleDefaults;

        var plan = await SetOwnerAsync(loaded.Principal, calendar, actorId, transfer, cancellationToken).ConfigureAwait(false);
        if (calendar.Owner == formerOwner)
        {
            throw Validation.Failed("groupId", "The calendar already belongs to this owner.");
        }

        var subject = plan.BillingOwnerId;
        if (subject != formerSubject)
        {
            await ApplyPlanAsync(calendar, plan, transfer.AcceptFreeze, cancellationToken).ConfigureAwait(false);
        }

        var grants = loaded.Grants.ToList();
        foreach (var redundant in loaded.Grants.Where(g => g.PrincipalType == calendar.Owner.Type && g.PrincipalId == calendar.Owner.Id))
        {
            grants.Remove(redundant);
            db.CalendarGrants.Remove(redundant);
            audit.Record(CalendarAuditActions.GrantRemoved, CalendarAuditActions.ResourceType, calendarId.ToString(), CalendarGrantService.State(redundant), null, subject);
        }

        if (transfer.KeepGroupAccess && formerOwner.Type == PrincipalType.Group)
        {
            foreach (var grant in GrantsFor(calendarId, formerOwner.Id!.Value, formerDefaults))
            {
                grant.CreatedBy = actorId;
                grant.CreatedAt = grant.UpdatedAt = clock.Now();
                grants.Add(grant);
                db.CalendarGrants.Add(grant);
                audit.Record(CalendarAuditActions.GrantCreated, CalendarAuditActions.ResourceType, calendarId.ToString(), null, CalendarGrantService.State(grant), subject);
            }
        }

        var after = calendar.ToAcl(grants);
        var level = PermissionEngine.ResolveCalendarLevel(loaded.Principal, after);
        if (level < CalendarLevel.Manage)
        {
            throw CalendarErrors.SelfLockout(); // an admin of the new group with admin → read
        }

        await audience.EnsureEditorsAsync(plan, rules => rules.WithCalendar(after), cancellationToken).ConfigureAwait(false);

        calendar.AclVersion++;
        calendar.UpdatedAt = clock.Now();
        audit.Record(CalendarAuditActions.Transferred, CalendarAuditActions.ResourceType, calendarId.ToString(), before, State(calendar), subject);
        await SaveAsync(cancellationToken).ConfigureAwait(false);

        // After the save: revocations bump the calendar row themselves.
        await aclVersions.BumpPrincipalsAsync([formerOwner, calendar.Owner], cancellationToken).ConfigureAwait(false);
        foreach (var affected in new[] { formerOwner, calendar.Owner })
        {
            await shares.OnGrantChangedAsync(loaded.Acl, after, affected, cancellationToken).ConfigureAwait(false);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return (new CalendarView(calendar, level), formerSubject);
    }

    /// <summary>Sets the new owner after checking that the actor may hand the calendar to it; returns its plan subject.</summary>
    private async Task<PlanSubject> SetOwnerAsync(PrincipalContext actor, Calendar calendar, Guid actorId, CalendarTransfer transfer, CancellationToken cancellationToken)
    {
        if (transfer.GroupId is not { } groupId)
        {
            if (transfer.RoleDefaults is not null)
            {
                throw Validation.Failed("groupRoleDefaults", "Role defaults apply to group calendars only.");
            }

            calendar.OwnerGroupId = null;
            calendar.OwnerUserId = actorId;
            calendar.RoleDefaults = GroupRoleDefaults.Default;
            return PlanSubject.User(actorId);
        }

        var role = actor.RoleIn(groupId) ?? throw GroupErrors.GroupNotFound();
        if (!GroupPolicy.Allows(role, GroupAction.CreateCalendar))
        {
            throw GroupErrors.InsufficientRole(GroupPolicy.RequiredRole(GroupAction.CreateCalendar), role);
        }

        calendar.OwnerUserId = null;
        calendar.OwnerGroupId = groupId;
        calendar.RoleDefaults = transfer.RoleDefaults?.ApplyTo(GroupRoleDefaults.Default) ?? GroupRoleDefaults.Default;
        return await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyPlanAsync(Calendar calendar, PlanSubject plan, bool acceptFreeze, CancellationToken cancellationToken)
    {
        // Serialized with creations and other transfers to the billing owner, so the count stays true until the commit.
        var subject = plan.BillingOwnerId;
        await db.LockAsync(subject, cancellationToken).ConfigureAwait(false);
        var entitled = await entitlements.GetAsync(plan, cancellationToken).ConfigureAwait(false);
        var owned = await db.CalendarsBilledTo(subject).CountAsync(cancellationToken).ConfigureAwait(false);
        var exceeded = PlanLimits.CheckAdd(PlanLimit.OwnedCalendars, entitled.Limits.OwnedCalendars, owned);
        if (exceeded is null)
        {
            calendar.FrozenAt = null;
            return;
        }

        if (!acceptFreeze)
        {
            throw CalendarErrors.TransferWouldFreeze(entitled, exceeded);
        }

        calendar.FrozenAt ??= clock.Now();
    }

    /// <summary>
    /// The role defaults as grants of the group. A grant reaches its role and every higher one, so each carries the
    /// lowest level of those: nobody gains through the transfer, even with defaults like admin below member.
    /// </summary>
    private static IEnumerable<CalendarGrantEntry> GrantsFor(Guid calendarId, Guid groupId, GroupRoleDefaults defaults)
    {
        var member = PermissionLevels.Min(defaults.Member, defaults.Admin);
        var viewer = PermissionLevels.Min(defaults.Viewer, member);
        var granted = CalendarLevel.None;
        foreach (var (role, level) in new[] { (GroupRole.Viewer, viewer), (GroupRole.Member, member), (GroupRole.Admin, defaults.Admin) })
        {
            if (level > granted)
            {
                granted = level;
                yield return CalendarGrantEntry.For(calendarId, Principal.Group(groupId, role), level);
            }
        }
    }

    private static TransferState State(Calendar calendar) =>
        new(calendar.Owner.ToString(), calendar.FrozenAt is not null, calendar.IsGroupOwned ? CalendarAudit.RoleDefaults(calendar.RoleDefaults) : null);

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw CalendarErrors.Changed();
        }
    }

    private sealed record TransferState(string Owner, bool Frozen, CalendarAudit.RoleDefaultsState? GroupRoleDefaults);
}
