using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Organizations;
using SCalendarPlus.Core.Organizations;

namespace SCalendarPlus.Api.Organizations;

/// <summary>An organization as one of its members sees it.</summary>
/// <param name="MyRole"><c>owner</c>, <c>admin</c> or <c>member</c>.</param>
/// <param name="Plan"><c>team</c> or <c>selfhost</c>; <c>free</c> without a subscription (it takes no groups then).</param>
public sealed record OrganizationResponse(Guid Id, string Name, string MyRole, int MemberCount, string Plan, DateTimeOffset CreatedAt)
{
    public static OrganizationResponse From(OrganizationView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new(
            view.Organization.Id,
            view.Organization.Name,
            OrganizationRoles.Format(view.MyRole),
            view.MemberCount,
            EntitlementErrors.PlanName(view.Plan),
            view.Organization.CreatedAt.ToDateTimeOffset());
    }
}

/// <param name="CanCreate">Organizations can be created on this instance.</param>
public sealed record OrganizationListResponse(IReadOnlyList<OrganizationResponse> Items, bool CanCreate);

public sealed class OrganizationRequest
{
    /// <summary>1–100 characters (trimmed).</summary>
    [Required]
    [StringLength(Organization.NameMaxLength)]
    public string Name { get; init; } = string.Empty;
}

/// <param name="Email">Only shown to admins and owners.</param>
public sealed record OrganizationMemberResponse(Guid UserId, string DisplayName, string? Email, string Role, DateTimeOffset JoinedAt);

public sealed record OrganizationMemberListResponse(IReadOnlyList<OrganizationMemberResponse> Items)
{
    public static OrganizationMemberListResponse From(IReadOnlyList<OrganizationMemberView> members) =>
        new([.. members.Select(m => new OrganizationMemberResponse(m.UserId, m.DisplayName, m.Email, OrganizationRoles.Format(m.Role), m.JoinedAt.ToDateTimeOffset()))]);
}

/// <param name="Role"><c>owner</c>, <c>admin</c> or <c>member</c>.</param>
public sealed record OrganizationMemberRequest([property: JsonRequired] string Role);

public sealed record OrganizationGroupResponse(Guid Id, string Name, int MemberCount, bool Frozen);

public sealed record OrganizationGroupListResponse(IReadOnlyList<OrganizationGroupResponse> Items)
{
    public static OrganizationGroupListResponse From(IReadOnlyList<OrganizationGroupView> groups) =>
        new([.. groups.Select(g => new OrganizationGroupResponse(g.Id, g.Name, g.MemberCount, g.Frozen))]);
}
