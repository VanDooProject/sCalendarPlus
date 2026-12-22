using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Organizations;

namespace SCalenderPlus.Application.Organizations;

/// <summary>Audit actions of organizations (resource type <see cref="ResourceType"/>, subject = the organization).</summary>
public static class OrganizationAuditActions
{
    public const string ResourceType = "organization";

    public const string Created = "organization.created";
    public const string Updated = "organization.updated";
    public const string Deleted = "organization.deleted";
    public const string MemberAdded = "organization.member.added";
    public const string MemberRemoved = "organization.member.removed";
    public const string MemberRoleChanged = "organization.member.role_changed";
}

internal static class OrganizationErrors
{
    /// <summary>Unknown, or not a member: indistinguishable.</summary>
    public static AppException NotFound() => new(ErrorCodes.NotFound, "Organization not found.");

    public static AppException NotAvailable() => new(ErrorCodes.NotFound, "Organizations are not available on this instance.");

    public static AppException MemberNotFound() => new(ErrorCodes.NotFound, "Member not found.");

    public static AppException InsufficientRole(OrganizationRole required, OrganizationRole actual) =>
        new(ErrorCodes.InsufficientPermission, $"This needs the organization role {OrganizationRoles.Format(required)}.", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["required"] = OrganizationRoles.Format(required),
            ["actual"] = OrganizationRoles.Format(actual),
        });

    public static AppException LastOwner() =>
        new(ErrorCodes.LastOwner, "The organization needs at least one owner: make someone else owner first, or delete the organization.");

    public static AppException Changed() =>
        new(ErrorCodes.PreconditionFailed, "The organization was changed meanwhile. Reload it and try again.");

    public static AppException Conflict(string detail) => new(ErrorCodes.Conflict, detail);

    /// <summary>Only a paid organization takes groups; otherwise every new one would come with another set of Free limits.</summary>
    public static AppException NeedsTeam(PlanEntitlements entitlements) =>
        new(ErrorCodes.FeatureNotInPlan, "Subscribe to Team before you add groups to the organization.", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["feature"] = "organizations",
            ["plan"] = EntitlementErrors.PlanName(entitlements.Plan),
            ["trialEndsAt"] = null,
        });

    public static bool TakesGroups(Plan plan) => plan is Plan.Team or Plan.SelfHost;
}
