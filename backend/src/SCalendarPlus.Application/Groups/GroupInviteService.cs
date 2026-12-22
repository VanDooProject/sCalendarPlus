using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Groups;

/// <param name="Email">Invite by email (single use) when set; otherwise an invite link.</param>
/// <param name="ExpiresInDays">1–30; default 14 for email invites, 7 for links.</param>
/// <param name="MaxUses">Links only: 1–1000, default 50. Email invites are single-use.</param>
public sealed record NewInvite(string? Email, GroupRole Role, int? ExpiresInDays = null, int? MaxUses = null);

/// <summary>What the invite page shows before joining; nothing that identifies the invited address or the members.</summary>
/// <param name="InviterName">Display name of whoever created the invite (null if that account is gone).</param>
public sealed record InvitePreview(string GroupName, string? InviterName, GroupRole Role, Instant ExpiresAt);

/// <param name="Link">The invite link with the token (links only, shown once); email invites are only sent by email.</param>
public sealed record CreatedInvite(GroupInvite Invite, Uri? Link);

/// <summary>
/// Group invites by email and by link (issue #36). Tokens are 32 random bytes (base64url), stored only as
/// SHA-256 hashes. Email invites bind to the <b>verified</b> address: accepting needs a confirmed account with
/// that email, and confirming an email address joins every pending invite for it
/// (<see cref="JoinPendingEmailInvitesAsync"/>). Responses never reveal whether an address has an account.
/// With <see cref="EmailOptions.Enabled"/> off only links can be created (<c>email_disabled</c> otherwise) and
/// accepting needs no confirmed address.
/// </summary>
public sealed class GroupInviteService(
    IAppDbContext db,
    IAuditLog audit,
    IUserDirectory users,
    IEmailOutbox outbox,
    IUserNotifier notifier,
    GroupEmails emails,
    IEntitlementService entitlements,
    AudienceService audience,
    IEnumerable<IGroupMembershipObserver> observers,
    GroupService groups,
    IOptions<EmailOptions> emailOptions,
    IClock clock)
{
    public async Task<CreatedInvite> CreateAsync(Guid actorId, Guid groupId, NewInvite request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (group, actor) = await LoadAsync(actorId, groupId, cancellationToken).ConfigureAwait(false);
        var email = request.Email?.Trim();
        var isLink = string.IsNullOrEmpty(email);

        if (!isLink && !emailOptions.Value.Enabled)
        {
            throw new AppException(ErrorCodes.EmailDisabled, "Email is turned off on this instance; create an invite link instead.");
        }

        var decision = MembershipPolicy.CheckInvite(actor.Role, request.Role, isLink, group.FrozenAt is not null);
        if (!decision.IsAllowed)
        {
            throw GroupErrors.From(decision, actor.Role);
        }

        // A full group takes no new invites (plans.md: "no new invites"); joins are checked again.
        await entitlements.EnsureCanAddGroupMemberAsync(group.Id, group.BillingSubjectId, cancellationToken).ConfigureAwait(false);
        await EnsureEditorsAsync(group, Guid.CreateVersion7(), request.Role, cancellationToken).ConfigureAwait(false); // somebody new

        if (!isLink && request.MaxUses is not null and not 1)
        {
            throw Validation.Failed("maxUses", "Email invites are single-use; leave maxUses out.");
        }

        if (request.MaxUses is < 1 or > GroupInvite.MaxLinkUses)
        {
            throw Validation.Failed("maxUses", $"Use 1 to {GroupInvite.MaxLinkUses} uses.");
        }

        if (request.ExpiresInDays is < 1 or > GroupInvite.MaxExpiryDays)
        {
            throw Validation.Failed("expiresInDays", $"Invites expire after 1 to {GroupInvite.MaxExpiryDays} days.");
        }

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var now = clock.Now();
        var invite = new GroupInvite
        {
            Id = Guid.CreateVersion7(),
            GroupId = groupId,
            Email = isLink ? null : email,
            NormalizedEmail = isLink ? null : users.NormalizeEmail(email!),
            TokenHash = HashToken(token),
            Role = request.Role,
            MaxUses = isLink ? request.MaxUses ?? GroupInvite.DefaultLinkUses : 1,
            ExpiresAt = now + Duration.FromDays(request.ExpiresInDays ?? (isLink ? GroupInvite.DefaultLinkExpiryDays : GroupInvite.DefaultEmailExpiryDays)),
            CreatedBy = actorId,
            CreatedAt = now,
        };

        if (!isLink)
        {
            // One valid invite per address: a new one replaces pending ones (e.g. resent with another role).
            var previous = await db.GroupInvites
                .Where(i => i.GroupId == groupId && i.NormalizedEmail == invite.NormalizedEmail && i.RevokedAt == null && i.Uses < i.MaxUses && i.ExpiresAt > now)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var old in previous)
            {
                old.RevokedAt = now;
                audit.Record(GroupAuditActions.InviteRevoked, GroupAuditActions.ResourceType, groupId.ToString(), InviteState(old), new { RevokedAt = now.ToDateTimeOffset(), ReplacedBy = invite.Id }, group.BillingSubjectId);
            }

            var inviter = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(actorId);
            var recipient = await users.FindByEmailAsync(email!, cancellationToken).ConfigureAwait(false);
            outbox.Queue(emails.Invitation(email!, recipient?.Locale ?? inviter?.Locale ?? "en", inviter?.DisplayName ?? "Someone", group.Name, invite.Role, token, invite.ExpiresAt));
            // The mail above goes to any address; an existing account is also notified in the app and in its Telegram chat.
            if (recipient is { EmailVerified: true })
            {
                await notifier.QueueAsync(
                    [recipient.Id],
                    NotificationType.GroupInvite,
                    _ => emails.InvitationNotice(recipient.Locale, inviter?.DisplayName ?? "Someone", group.Name, invite.Role, token),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        db.GroupInvites.Add(invite);
        audit.Record(GroupAuditActions.InviteCreated, GroupAuditActions.ResourceType, groupId.ToString(), null, InviteState(invite), group.BillingSubjectId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedInvite(invite, isLink ? emails.InviteLink(token) : null);
    }

    /// <summary>Pending (usable) invites of the group, ordered by id; admins and owners only.</summary>
    public async Task<Page<GroupInvite>> ListPendingAsync(Guid actorId, Guid groupId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var (_, actor) = await LoadAsync(actorId, groupId, cancellationToken).ConfigureAwait(false);
        if (!MembershipPolicy.CanManageInvites(actor.Role))
        {
            throw GroupErrors.InsufficientRole(GroupRole.Admin, actor.Role);
        }

        var now = clock.Now();
        var invites = db.GroupInvites.AsNoTracking()
            .Where(i => i.GroupId == groupId && i.RevokedAt == null && i.Uses < i.MaxUses && i.ExpiresAt > now);
        if (page.After is { } after)
        {
            invites = invites.Where(i => i.Id > after);
        }

        var rows = await invites.OrderBy(i => i.Id).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return page.ToPage(rows, i => i.Id);
    }

    /// <summary>Revokes an invite (idempotent: revoking an expired, used or revoked invite is a no-op).</summary>
    public async Task RevokeAsync(Guid actorId, Guid inviteId, CancellationToken cancellationToken = default)
    {
        var invite = await db.GroupInvites.SingleOrDefaultAsync(i => i.Id == inviteId, cancellationToken).ConfigureAwait(false)
            ?? throw GroupErrors.InviteNotFound();
        var actor = await db.GroupMembers.AsNoTracking()
            .SingleOrDefaultAsync(m => m.GroupId == invite.GroupId && m.UserId == actorId, cancellationToken).ConfigureAwait(false)
            ?? throw GroupErrors.InviteNotFound();

        var decision = MembershipPolicy.CheckInviteRevocation(actor.Role, invite.Role);
        if (!decision.IsAllowed)
        {
            throw GroupErrors.From(decision, actor.Role);
        }

        var now = clock.Now();
        if (!invite.IsPending(now))
        {
            return;
        }

        var billingOwner = await db.Groups.Where(g => g.Id == invite.GroupId).Select(g => g.OrganizationId ?? g.OwnerUserId).SingleAsync(cancellationToken).ConfigureAwait(false);
        invite.RevokedAt = now;
        audit.Record(GroupAuditActions.InviteRevoked, GroupAuditActions.ResourceType, invite.GroupId.ToString(), InviteState(invite), new { RevokedAt = now.ToDateTimeOffset() }, billingOwner);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The group name, inviter and role of a usable invite, for the invite page before signing in and accepting
    /// (the token is the credential, like when accepting).
    /// </summary>
    /// <exception cref="AppException"><c>token_invalid</c> (unknown, expired, revoked, used up — alike).</exception>
    public async Task<InvitePreview> PreviewAsync(string token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        var hash = HashToken(token.Trim());
        var now = clock.Now();
        var found = await db.GroupInvites.AsNoTracking()
            .Where(i => i.TokenHash == hash)
            .Join(db.Groups, i => i.GroupId, g => g.Id, (i, g) => new { Invite = i, GroupName = g.Name })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is null || !found.Invite.IsPending(now))
        {
            throw GroupErrors.InviteInvalid();
        }

        var inviter = (await users.GetAsync([found.Invite.CreatedBy], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(found.Invite.CreatedBy);
        return new InvitePreview(found.GroupName, inviter?.DisplayName, found.Invite.Role, found.Invite.ExpiresAt);
    }

    /// <summary>
    /// Joins the group of the invite. The caller's email must be verified (the endpoint's policy); email invites
    /// additionally need the same address. Members accepting again keep their role (an email invite is used up,
    /// a link use is not counted).
    /// </summary>
    /// <exception cref="AppException"><c>token_invalid</c> (unknown, expired, revoked, used up), <c>invite_email_mismatch</c>.</exception>
    public async Task<GroupView> AcceptAsync(Guid actorId, string token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        var hash = HashToken(token.Trim());
        var now = clock.Now();
        var invite = await db.GroupInvites.AsNoTracking().SingleOrDefaultAsync(i => i.TokenHash == hash, cancellationToken).ConfigureAwait(false);
        if (invite is null || !invite.IsPending(now))
        {
            throw GroupErrors.InviteInvalid();
        }

        var actor = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(actorId);
        if (actor is null || (!actor.EmailVerified && emailOptions.Value.Enabled))
        {
            throw new AppException(ErrorCodes.EmailNotVerified, "Confirm your email address to accept invitations.");
        }

        if (!invite.IsLink && invite.NormalizedEmail != users.NormalizeEmail(actor.Email))
        {
            throw new AppException(ErrorCodes.InviteEmailMismatch, "This invitation was sent to another email address. Sign in with that address to accept it.");
        }

        await db.InTransactionAsync(
            async ct =>
            {
                await JoinAsync(invite, actorId, auto: false, now, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        return await groups.GetAsync(actorId, invite.GroupId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Joins every pending email invite for <paramref name="verifiedEmail"/> — call it in the transaction that
    /// confirms the user's email address (confirmation link, password reset). Invites the user can't use any more
    /// (group over its member limit) stay pending.
    /// </summary>
    /// <returns>The groups joined.</returns>
    public async Task<IReadOnlyList<Guid>> JoinPendingEmailInvitesAsync(Guid userId, string verifiedEmail, CancellationToken cancellationToken = default)
    {
        var normalized = users.NormalizeEmail(verifiedEmail);
        var now = clock.Now();
        var invites = await db.GroupInvites.AsNoTracking()
            .Where(i => i.NormalizedEmail == normalized && i.RevokedAt == null && i.Uses < i.MaxUses && i.ExpiresAt > now)
            .OrderBy(i => i.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var joined = new List<Guid>();
        foreach (var invite in invites)
        {
            try
            {
                if (await JoinAsync(invite, userId, auto: true, now, cancellationToken).ConfigureAwait(false))
                {
                    joined.Add(invite.GroupId);
                }
            }
            catch (AppException e) when (e.Code is ErrorCodes.PlanLimitReached or ErrorCodes.GroupFrozen or ErrorCodes.TokenInvalid)
            {
                // Refused before anything was written (group full or frozen, invite used up meanwhile): confirming
                // the address must still succeed; the invite of a full or frozen group stays pending.
            }
        }

        return joined;
    }

    /// <returns>True when the user became a member (false: already one).</returns>
    private async Task<bool> JoinAsync(GroupInvite invite, Guid userId, bool auto, Instant now, CancellationToken cancellationToken)
    {
        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == invite.GroupId, cancellationToken).ConfigureAwait(false);
        var isMember = await db.GroupMembers.AnyAsync(m => m.GroupId == invite.GroupId && m.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (isMember && invite.IsLink)
        {
            return false;
        }

        if (!isMember)
        {
            // Frozen groups take no new members (MembershipPolicy), also through invites created before the freeze.
            if (group.FrozenAt is not null)
            {
                throw GroupErrors.Frozen();
            }

            await entitlements.EnsureCanAddGroupMemberAsync(group.Id, group.BillingSubjectId, cancellationToken).ConfigureAwait(false);
            await EnsureEditorsAsync(group, userId, invite.Role, cancellationToken).ConfigureAwait(false);
        }

        // Atomic use: parallel accepts of the last use cannot both succeed.
        var used = await db.GroupInvites
            .Where(i => i.Id == invite.Id && i.RevokedAt == null && i.Uses < i.MaxUses && i.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Uses, i => i.Uses + 1), cancellationToken).ConfigureAwait(false);
        if (used == 0)
        {
            throw GroupErrors.InviteInvalid();
        }

        if (isMember)
        {
            return false;
        }

        // Touch the group row like every membership change, so a concurrent role change or removal that read the
        // old state fails with 412. Unconditional (no xmin check): parallel joins don't invalidate each other, and
        // the invite row lock above already serializes the joiners of one invite. Gone meanwhile → invalid invite.
        var touched = await db.Groups.Where(g => g.Id == group.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.UpdatedAt, now), cancellationToken).ConfigureAwait(false);
        if (touched == 0)
        {
            throw GroupErrors.InviteInvalid();
        }

        db.GroupMembers.Add(new GroupMember { GroupId = group.Id, UserId = userId, Role = invite.Role, JoinedAt = now, UpdatedAt = now });
        await users.BumpAclVersionAsync([userId], cancellationToken).ConfigureAwait(false);
        foreach (var observer in observers)
        {
            await observer.OnMembershipChangedAsync(new MembershipChange(group.Id, userId, null, invite.Role, MembershipChangeKind.Joined), cancellationToken).ConfigureAwait(false);
        }

        audit.Record(
            GroupAuditActions.MemberJoined,
            GroupAuditActions.ResourceType,
            group.Id.ToString(),
            null,
            new { UserId = userId, Role = GroupRoles.Format(invite.Role), InviteId = invite.Id, Via = invite.IsLink ? "link" : "email", Automatic = auto },
            group.BillingSubjectId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private Task EnsureEditorsAsync(Group group, Guid userId, GroupRole role, CancellationToken cancellationToken) =>
        audience.EnsureEditorsAsync(PlanSubject.Group(group.Id, group.BillingSubjectId), rules => rules.WithMember(group.Id, userId, role), cancellationToken);

    private async Task<(Group Group, GroupMember Actor)> LoadAsync(Guid actorId, Guid groupId, CancellationToken cancellationToken)
    {
        var actor = await db.GroupMembers.AsNoTracking()
            .SingleOrDefaultAsync(m => m.GroupId == groupId && m.UserId == actorId, cancellationToken).ConfigureAwait(false)
            ?? throw GroupErrors.GroupNotFound();
        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == groupId, cancellationToken).ConfigureAwait(false);
        return (group, actor);
    }

    internal static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static object InviteState(GroupInvite invite) => new
    {
        InviteId = invite.Id,
        Kind = invite.IsLink ? "link" : "email",
        invite.Email,
        Role = GroupRoles.Format(invite.Role),
        invite.MaxUses,
        ExpiresAt = invite.ExpiresAt.ToDateTimeOffset(),
    };
}
