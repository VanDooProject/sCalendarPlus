namespace SCalenderPlus.Core.Organizations;

/// <summary>Roles in an organization, totally ordered; stored as <c>smallint</c>. Independent of the roles in its groups.</summary>
public enum OrganizationRole : short
{
    /// <summary>Sees the organization and its members.</summary>
    Member = 0,

    /// <summary>Also sees plan, usage and groups, brings in own groups and manages members.</summary>
    Admin = 1,

    /// <summary>Also pays, renames and deletes it and appoints admins and owners.</summary>
    Owner = 2,
}

/// <summary>API representation of the roles: lowercase names.</summary>
public static class OrganizationRoles
{
    public static IReadOnlyList<OrganizationRole> All { get; } = [OrganizationRole.Member, OrganizationRole.Admin, OrganizationRole.Owner];

    public static string Format(OrganizationRole role) => role switch
    {
        OrganizationRole.Member => "member",
        OrganizationRole.Admin => "admin",
        OrganizationRole.Owner => "owner",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown organization role."),
    };

    /// <summary>Parses the exact lowercase name; anything else fails.</summary>
    public static bool TryParse(string? value, out OrganizationRole role)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(value, Format(candidate), StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }
}

public enum OrganizationAction
{
    /// <summary>See name, own role and the members. Everyone else gets 404.</summary>
    View,

    /// <summary>See plan, usage and groups.</summary>
    ViewUsage,

    /// <summary>Bring in a group one bills, or take any group out.</summary>
    ManageGroups,

    /// <summary>Add and remove members (<see cref="OrganizationPolicy.CanSetRole"/> limits which).</summary>
    ManageMembers,

    /// <summary>Create, change and delete the brands of its booking pages.</summary>
    ManageBrands,

    Rename,

    Delete,

    /// <summary>Subscribe, change and cancel.</summary>
    ManageBilling,
}

/// <summary>Who may do what in an organization, as pure functions; callers resolve "not a member" to 404 first.</summary>
public static class OrganizationPolicy
{
    public static OrganizationRole RequiredRole(OrganizationAction action) => action switch
    {
        OrganizationAction.View => OrganizationRole.Member,
        OrganizationAction.ViewUsage or OrganizationAction.ManageGroups or OrganizationAction.ManageMembers or OrganizationAction.ManageBrands => OrganizationRole.Admin,
        OrganizationAction.Rename or OrganizationAction.Delete or OrganizationAction.ManageBilling => OrganizationRole.Owner,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown organization action."),
    };

    public static bool Allows(OrganizationRole actor, OrganizationAction action) => actor >= RequiredRole(action);

    /// <summary>
    /// Changing a membership from <paramref name="current"/> to <paramref name="next"/> (null = no member): owners do
    /// everything, admins manage plain members, everyone may leave or lower their own role.
    /// </summary>
    public static bool CanSetRole(OrganizationRole actor, bool isSelf, OrganizationRole? current, OrganizationRole? next)
    {
        if (actor == OrganizationRole.Owner || (isSelf && (next is null || next <= current)))
        {
            return true;
        }

        return actor == OrganizationRole.Admin
            && (current is null or OrganizationRole.Member)
            && (next is null or OrganizationRole.Member);
    }
}
