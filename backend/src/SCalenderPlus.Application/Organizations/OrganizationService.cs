using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Erasures;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Organizations;

namespace SCalenderPlus.Application.Organizations;

/// <summary>An organization as one of its members sees it.</summary>
public sealed record OrganizationView(Organization Organization, OrganizationRole MyRole, int MemberCount, Plan Plan);

/// <param name="Email">Only for admins and owners.</param>
public sealed record OrganizationMemberView(Guid UserId, string DisplayName, string? Email, OrganizationRole Role, Instant JoinedAt);

public sealed record OrganizationGroupView(Guid Id, string Name, int MemberCount, bool Frozen);

/// <summary>
/// Organizations (docs/product/plans.md "Team"): they pay for the groups that belong to them. Membership gives no
/// access to calendars, and the roles in the groups stay as they are. Everyone who is no member gets 404.
/// Changes of one organization are serialized by a lock on its id.
/// </summary>
public sealed class OrganizationService(
    IAppDbContext db,
    AccessFence fence,
    IAuditLog audit,
    IUserDirectory users,
    IEntitlementService entitlements,
    PlanUsageService usage,
    AudienceService audience,
    PlanEnforcementService enforcement,
    BillingService billing,
    IBillingProvider provider,
    IOptions<BillingOptions> billingOptions,
    IErasureLog erasures,
    IClock clock)
{
    /// <summary>Whether organizations can be created here: self-hosted, or Team is for sale.</summary>
    public bool IsAvailable => billingOptions.Value.Provider == BillingProvider.None || provider.Sells(Plan.Team);

    public async Task<IReadOnlyList<OrganizationView>> ListMineAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        var rows = await (
            from m in db.OrganizationMembers.AsNoTracking()
            where m.UserId == actorId
            join o in db.Organizations.AsNoTracking() on m.OrganizationId equals o.Id
            orderby o.Id
            select new { Organization = o, m.Role, Count = db.OrganizationMembers.Count(x => x.OrganizationId == o.Id) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var views = new List<OrganizationView>(rows.Count);
        foreach (var row in rows)
        {
            views.Add(new(row.Organization, row.Role, row.Count, await PlanAsync(row.Organization.Id, cancellationToken).ConfigureAwait(false)));
        }

        return views;
    }

    public async Task<OrganizationView> GetAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        var role = await RequireAsync(actorId, organizationId, OrganizationAction.View, cancellationToken).ConfigureAwait(false);
        return await ViewAsync(await db.Organizations.AsNoTracking().SingleAsync(o => o.Id == organizationId, cancellationToken).ConfigureAwait(false), role, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The creator becomes its owner.</summary>
    /// <exception cref="AppException"><c>not_found</c> where Team is not sold.</exception>
    public async Task<OrganizationView> CreateAsync(Guid actorId, string name, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            throw OrganizationErrors.NotAvailable();
        }

        var now = clock.Now();
        var organization = new Organization { Id = Guid.CreateVersion7(), Name = ValidName(name), CreatedBy = actorId, CreatedAt = now, UpdatedAt = now };
        db.Organizations.Add(organization);
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = organization.Id, UserId = actorId, Role = OrganizationRole.Owner, JoinedAt = now });
        Record(OrganizationAuditActions.Created, organization.Id, null, new { organization.Name });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await ViewAsync(organization, OrganizationRole.Owner, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="precondition">Checks If-Match against the current state, after authorization.</param>
    public Task<OrganizationView> RenameAsync(Guid actorId, Guid organizationId, string name, Action<OrganizationView> precondition, CancellationToken cancellationToken = default) =>
        LockedAsync(organizationId, async ct =>
        {
            var role = await RequireAsync(actorId, organizationId, OrganizationAction.Rename, ct).ConfigureAwait(false);
            var organization = await db.Organizations.SingleAsync(o => o.Id == organizationId, ct).ConfigureAwait(false);
            precondition(await ViewAsync(organization, role, ct).ConfigureAwait(false));
            var valid = ValidName(name);
            if (organization.Name != valid)
            {
                Record(OrganizationAuditActions.Updated, organizationId, new { organization.Name }, new { Name = valid });
                organization.Name = valid;
                organization.UpdatedAt = clock.Now();
                await SaveAsync(ct).ConfigureAwait(false);
            }

            return await ViewAsync(organization, role, ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <exception cref="AppException"><c>conflict</c> while it has groups or a running subscription.</exception>
    public Task DeleteAsync(Guid actorId, Guid organizationId, Action<OrganizationView> precondition, CancellationToken cancellationToken = default) =>
        LockedAsync(organizationId, async ct =>
        {
            var role = await RequireAsync(actorId, organizationId, OrganizationAction.Delete, ct).ConfigureAwait(false);
            var organization = await db.Organizations.SingleAsync(o => o.Id == organizationId, ct).ConfigureAwait(false);
            precondition(await ViewAsync(organization, role, ct).ConfigureAwait(false));
            if (await db.Groups.AnyAsync(g => g.OrganizationId == organizationId, ct).ConfigureAwait(false))
            {
                throw OrganizationErrors.Conflict("Take the groups out of the organization first.");
            }

            // Unpaid and paused ones too: they still exist at the provider and could charge again.
            if (await db.Subscriptions.AnyAsync(s => s.SubjectId == organizationId && s.Status != SubscriptionStatus.Canceled && s.Status != SubscriptionStatus.Incomplete, ct).ConfigureAwait(false))
            {
                throw OrganizationErrors.Conflict("Cancel the subscription first. The organization can be deleted once it has ended.");
            }

            await db.RemoveGrantsOfAsync(organizationId, ct).ConfigureAwait(false);
            Record(OrganizationAuditActions.Deleted, organizationId, new { organization.Name }, null);
            db.Organizations.Remove(organization);
            await erasures.RecordAsync(ErasureKinds.Organization, organizationId, ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public async Task<IReadOnlyList<OrganizationMemberView>> MembersAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        var role = await RequireAsync(actorId, organizationId, OrganizationAction.View, cancellationToken).ConfigureAwait(false);
        var members = await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId)
            .OrderByDescending(m => m.Role).ThenBy(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var profiles = await users.GetAsync([.. members.Select(m => m.UserId)], cancellationToken).ConfigureAwait(false);
        var showEmail = OrganizationPolicy.Allows(role, OrganizationAction.ManageMembers);
        return [.. members.Select(m => profiles.TryGetValue(m.UserId, out var user)
            ? new OrganizationMemberView(m.UserId, user.DisplayName, showEmail ? user.Email : null, m.Role, m.JoinedAt)
            : new OrganizationMemberView(m.UserId, string.Empty, null, m.Role, m.JoinedAt))];
    }

    /// <summary>
    /// Adds someone or changes their role. Only people who share a group with the actor can be added; anyone else
    /// fails like an unknown id (no existence leak).
    /// </summary>
    /// <exception cref="AppException"><c>insufficient_permission</c>, <c>last_owner</c>, <c>validation_failed</c>.</exception>
    public Task SetMemberAsync(Guid actorId, Guid organizationId, Guid userId, OrganizationRole newRole, CancellationToken cancellationToken = default) =>
        LockedAsync(organizationId, async ct =>
        {
            var actorRole = await RequireAsync(actorId, organizationId, OrganizationAction.View, ct).ConfigureAwait(false);
            var member = await db.OrganizationMembers.SingleOrDefaultAsync(m => m.OrganizationId == organizationId && m.UserId == userId, ct).ConfigureAwait(false);
            await EnsureCanSetAsync(organizationId, actorRole, userId == actorId, member?.Role, newRole, ct).ConfigureAwait(false);
            if (member is null)
            {
                if (!await SharesGroupAsync(actorId, userId, ct).ConfigureAwait(false))
                {
                    throw Validation.Failed("userId", "Pick someone who shares a group with you.");
                }

                db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = organizationId, UserId = userId, Role = newRole, JoinedAt = clock.Now() });
                Record(OrganizationAuditActions.MemberAdded, organizationId, null, State(userId, newRole));
            }
            else if (member.Role != newRole)
            {
                Record(OrganizationAuditActions.MemberRoleChanged, organizationId, State(userId, member.Role), State(userId, newRole));
                member.Role = newRole;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Removes a member, or leaves when <paramref name="userId"/> is the actor. Their groups stay in the organization.</summary>
    public Task RemoveMemberAsync(Guid actorId, Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        LockedAsync(organizationId, async ct =>
        {
            var actorRole = await RequireAsync(actorId, organizationId, OrganizationAction.View, ct).ConfigureAwait(false);
            var member = await db.OrganizationMembers.SingleOrDefaultAsync(m => m.OrganizationId == organizationId && m.UserId == userId, ct).ConfigureAwait(false)
                ?? throw OrganizationErrors.MemberNotFound();
            await EnsureCanSetAsync(organizationId, actorRole, userId == actorId, member.Role, null, ct).ConfigureAwait(false);
            db.OrganizationMembers.Remove(member);
            Record(OrganizationAuditActions.MemberRemoved, organizationId, State(userId, member.Role), null);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public async Task<IReadOnlyList<OrganizationGroupView>> GroupsAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ViewUsage, cancellationToken).ConfigureAwait(false);
        return await db.Groups.AsNoTracking().Where(g => g.OrganizationId == organizationId).OrderBy(g => g.Id)
            .Select(g => new OrganizationGroupView(g.Id, g.Name, db.GroupMembers.Count(m => m.GroupId == g.Id), g.FrozenAt != null))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Brings in a group the actor is the billing owner of: from now on the organization's plan governs it.</summary>
    /// <exception cref="AppException"><c>feature_not_in_plan</c> without Team, <c>conflict</c> while it belongs to another organization.</exception>
    public async Task AddGroupAsync(Guid actorId, Guid organizationId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var changed = await LockedAsync(organizationId, async ct =>
        {
            await RequireAsync(actorId, organizationId, OrganizationAction.ManageGroups, ct).ConfigureAwait(false);
            if (!await db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == actorId, ct).ConfigureAwait(false))
            {
                throw GroupErrors.GroupNotFound();
            }

            var group = await db.Groups.SingleAsync(g => g.Id == groupId, ct).ConfigureAwait(false);
            if (group.OwnerUserId != actorId)
            {
                throw new AppException(ErrorCodes.InsufficientPermission, "Only the group's billing owner can bring it into an organization.");
            }

            if (group.OrganizationId == organizationId)
            {
                return false;
            }

            if (group.OrganizationId is not null)
            {
                throw OrganizationErrors.Conflict("The group belongs to another organization. Take it out there first.");
            }

            var plan = await entitlements.GetAsync(organizationId, ct).ConfigureAwait(false);
            if (!OrganizationErrors.TakesGroups(plan.Plan))
            {
                throw OrganizationErrors.NeedsTeam(plan);
            }

            await MoveAsync(group, organizationId, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken, groupId).ConfigureAwait(false);
        if (changed)
        {
            await EnforceBothAsync(organizationId, actorId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes a group out: its billing owner's own plan governs it again. For admins of the organization and for the
    /// group's billing owner, who need not be a member of the organization.
    /// </summary>
    public async Task RemoveGroupAsync(Guid actorId, Guid organizationId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var billingOwnerId = await LockedAsync(organizationId, async ct =>
        {
            var group = await db.Groups.SingleOrDefaultAsync(g => g.Id == groupId && g.OrganizationId == organizationId, ct).ConfigureAwait(false);
            if (group?.OwnerUserId != actorId)
            {
                await RequireAsync(actorId, organizationId, OrganizationAction.ManageGroups, ct).ConfigureAwait(false);
            }

            if (group is null)
            {
                throw GroupErrors.GroupNotFound();
            }

            await MoveAsync(group, null, ct).ConfigureAwait(false);
            return group.OwnerUserId;
        }, cancellationToken, groupId).ConfigureAwait(false);
        await EnforceBothAsync(billingOwnerId, organizationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The organization's plan with its limits and usage.</summary>
    public async Task<(PlanEntitlements Entitlements, PlanUsage Usage)> UsageAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ViewUsage, cancellationToken).ConfigureAwait(false);
        return (await entitlements.GetAsync(organizationId, cancellationToken).ConfigureAwait(false), await usage.GetAsync(organizationId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<BillingOverview> BillingAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ManageBilling, cancellationToken).ConfigureAwait(false);
        return await billing.GetAsync(BillingAccount.Organization(organizationId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The checkout page for Team, with the seats in use now.</summary>
    public async Task<Uri> CheckoutAsync(Guid actorId, Guid organizationId, BillingInterval interval, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ManageBilling, cancellationToken).ConfigureAwait(false);
        var name = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.Name).SingleAsync(cancellationToken).ConfigureAwait(false);
        var seats = (await audience.CountAsync(organizationId, cancellationToken).ConfigureAwait(false)).Seats;
        return await billing.CheckoutAsync(BillingAccount.Organization(organizationId), actorId, interval, seats, name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The checkout page for own branding, on top of Team.</summary>
    public async Task<Uri> CheckoutBrandingAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ManageBilling, cancellationToken).ConfigureAwait(false);
        var name = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.Name).SingleAsync(cancellationToken).ConfigureAwait(false);
        return await billing.CheckoutAddOnAsync(BillingAccount.Organization(organizationId), actorId, AddOn.Branding, name, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Uri> PortalAsync(Guid actorId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, organizationId, OrganizationAction.ManageBilling, cancellationToken).ConfigureAwait(false);
        return await billing.PortalAsync(BillingAccount.Organization(organizationId), actorId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The actor's role, when it allows <paramref name="action"/>.</summary>
    /// <exception cref="AppException"><c>not_found</c> for everyone who is no member, <c>insufficient_permission</c>.</exception>
    internal async Task<OrganizationRole> RequireAsync(Guid actorId, Guid organizationId, OrganizationAction action, CancellationToken cancellationToken)
    {
        var role = await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.UserId == actorId)
            .Select(m => (OrganizationRole?)m.Role).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw OrganizationErrors.NotFound();
        return OrganizationPolicy.Allows(role, action) ? role : throw OrganizationErrors.InsufficientRole(OrganizationPolicy.RequiredRole(action), role);
    }

    private async Task EnsureCanSetAsync(Guid organizationId, OrganizationRole actorRole, bool isSelf, OrganizationRole? current, OrganizationRole? next, CancellationToken cancellationToken)
    {
        if (!OrganizationPolicy.CanSetRole(actorRole, isSelf, current, next))
        {
            var adminSuffices = !isSelf && OrganizationPolicy.CanSetRole(OrganizationRole.Admin, isSelf, current, next);
            throw OrganizationErrors.InsufficientRole(adminSuffices ? OrganizationRole.Admin : OrganizationRole.Owner, actorRole);
        }

        if (current == OrganizationRole.Owner && next != OrganizationRole.Owner
            && await db.OrganizationMembers.CountAsync(m => m.OrganizationId == organizationId && m.Role == OrganizationRole.Owner, cancellationToken).ConfigureAwait(false) <= 1)
        {
            throw OrganizationErrors.LastOwner();
        }
    }

    private Task<bool> SharesGroupAsync(Guid actorId, Guid userId, CancellationToken cancellationToken) =>
        db.GroupMembers.AnyAsync(m => m.UserId == userId && db.GroupMembers.Any(a => a.GroupId == m.GroupId && a.UserId == actorId), cancellationToken);

    private async Task MoveAsync(Group group, Guid? organizationId, CancellationToken cancellationToken)
    {
        var before = new { Organization = await NameAsync(group.OrganizationId, cancellationToken).ConfigureAwait(false) };
        group.OrganizationId = organizationId;
        group.UpdatedAt = clock.Now();
        audit.Record(
            GroupAuditActions.OrganizationChanged,
            GroupAuditActions.ResourceType,
            group.Id.ToString(),
            before,
            new { Organization = await NameAsync(organizationId, cancellationToken).ConfigureAwait(false) },
            group.BillingSubjectId);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> NameAsync(Guid? organizationId, CancellationToken cancellationToken) =>
        organizationId is null ? null : await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.Name).SingleAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The group and its calendars count against <paramref name="to"/> now and make room for <paramref name="from"/>.</summary>
    private async Task EnforceBothAsync(Guid to, Guid from, CancellationToken cancellationToken)
    {
        await enforcement.EnforceAsync(to, cancellationToken).ConfigureAwait(false);
        await enforcement.EnforceAsync(from, cancellationToken).ConfigureAwait(false);
    }

    private async Task<OrganizationView> ViewAsync(Organization organization, OrganizationRole role, CancellationToken cancellationToken) => new(
        organization,
        role,
        await db.OrganizationMembers.CountAsync(m => m.OrganizationId == organization.Id, cancellationToken).ConfigureAwait(false),
        await PlanAsync(organization.Id, cancellationToken).ConfigureAwait(false));

    private async Task<Plan> PlanAsync(Guid organizationId, CancellationToken cancellationToken) =>
        (await entitlements.GetAsync(organizationId, cancellationToken).ConfigureAwait(false)).Plan;

    /// <param name="groupId">The group whose billing changes; rows are locked before subjects (<see cref="AccessFence"/>).</param>
    private Task<T> LockedAsync<T>(Guid organizationId, Func<CancellationToken, Task<T>> change, CancellationToken cancellationToken, Guid? groupId = null) =>
        db.InTransactionAsync(async ct =>
        {
            if (groupId is { } id)
            {
                await fence.ForChangeAsync([], [id], [], ct).ConfigureAwait(false);
            }

            await db.LockAsync(organizationId, ct).ConfigureAwait(false);
            return await change(ct).ConfigureAwait(false);
        }, cancellationToken);

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw OrganizationErrors.Changed();
        }
    }

    private void Record(string action, Guid organizationId, object? before, object? after) =>
        audit.Record(action, OrganizationAuditActions.ResourceType, organizationId.ToString(), before, after, organizationId);

    private static object State(Guid userId, OrganizationRole role) => new { UserId = userId, Role = OrganizationRoles.Format(role) };

    private static string ValidName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is >= 1 and <= Organization.NameMaxLength
            ? trimmed
            : throw Validation.Failed("name", $"The name must have 1 to {Organization.NameMaxLength} characters.");
    }
}
