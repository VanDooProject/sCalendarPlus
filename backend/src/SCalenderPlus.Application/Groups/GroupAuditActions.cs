namespace SCalenderPlus.Application.Groups;

/// <summary>
/// Audit actions of groups (<c>audit_events.action</c>, resource type <see cref="ResourceType"/>, resource id =
/// group id; the subject is the group's billing owner). Every mutation of a group, its memberships and invites
/// is recorded with before/after.
/// </summary>
public static class GroupAuditActions
{
    public const string ResourceType = "group";

    public const string Created = "group.created";
    public const string Updated = "group.updated";
    public const string Deleted = "group.deleted";
    public const string Frozen = "group.frozen";
    public const string Unfrozen = "group.unfrozen";
    public const string BillingOwnerTransferred = "group.billing_owner_transferred";

    /// <summary>The group joined or left an organization (before/after <c>{ organization }</c>, its name).</summary>
    public const string OrganizationChanged = "group.organization_changed";
    public const string MemberRoleChanged = "group.member.role_changed";
    public const string MemberRemoved = "group.member.removed";
    public const string MemberLeft = "group.member.left";
    public const string MemberJoined = "group.member.joined";

    /// <summary>The last owner's account was deleted: the longest-standing member of the highest role became owner (and billing owner if needed).</summary>
    public const string OwnerHandedOver = "group.owner_handed_over";
    public const string InviteCreated = "group.invite.created";
    public const string InviteRevoked = "group.invite.revoked";
}
