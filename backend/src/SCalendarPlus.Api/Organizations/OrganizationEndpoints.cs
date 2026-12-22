using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Billing;
using SCalendarPlus.Api.Entitlements;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Organizations;
using SCalendarPlus.Core.Organizations;

namespace SCalendarPlus.Api.Organizations;

/// <summary><c>/api/v1/orgs</c>: organizations that pay for groups (<see cref="OrganizationService"/>). 404 for everyone who is no member.</summary>
internal static class OrganizationEndpoints
{
    public const string Tag = "Organizations";
    private const string ETagSource = "GET /api/v1/orgs/{id}";

    public static RouteGroupBuilder MapOrganizationEndpoints(this RouteGroupBuilder v1)
    {
        var orgs = v1.MapGroup("/orgs").WithTags(Tag);
        orgs.MapGet(string.Empty, ListAsync).WithName("ListOrganizations")
            .WithSummary("My organizations");
        orgs.MapPost(string.Empty, CreateAsync).WithName("CreateOrganization")
            .WithSummary("Create an organization (the caller becomes owner)")
            .WithDescription("404 on instances that do not sell the Team plan.");
        orgs.MapGet("/{id:guid}", GetAsync).WithName("GetOrganization")
            .WithSummary("An organization I am a member of (with ETag)");
        orgs.MapPatch("/{id:guid}", RenameAsync).WithName("RenameOrganization")
            .Accepts<OrganizationRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Rename (owners, requires If-Match)");
        orgs.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteOrganization")
            .WithSummary("Delete (owners, requires If-Match)")
            .WithDescription("409 conflict while it has groups or a subscription that has not ended.");

        orgs.MapGet("/{id:guid}/members", MembersAsync).WithName("ListOrganizationMembers")
            .WithSummary("Members, highest role first");
        orgs.MapPut("/{id:guid}/members/{userId:guid}", SetMemberAsync).WithName("SetOrganizationMember")
            .WithSummary("Add someone or change their role")
            .WithDescription("Owners give any role, admins add plain members; everyone may lower their own role. Only people who share a group with the caller can be added. Members get no access to calendars.");
        orgs.MapDelete("/{id:guid}/members/{userId:guid}", RemoveMemberAsync).WithName("RemoveOrganizationMember")
            .WithSummary("Remove a member, or leave with your own user id");

        orgs.MapGet("/{id:guid}/groups", GroupsAsync).WithName("ListOrganizationGroups")
            .WithSummary("Groups the organization pays for (admins and owners)");
        orgs.MapPut("/{id:guid}/groups/{groupId:guid}", AddGroupAsync).WithName("AddOrganizationGroup")
            .WithSummary("Bring in a group I am the billing owner of (admins and owners)")
            .WithDescription("The organization's plan governs the group and its calendars from now on. 402 feature_not_in_plan without the Team plan; 409 conflict while the group belongs to another organization.");
        orgs.MapDelete("/{id:guid}/groups/{groupId:guid}", RemoveGroupAsync).WithName("RemoveOrganizationGroup")
            .WithSummary("Take a group out (admins, owners, and the group's billing owner)")
            .WithDescription("The plan of the group's billing owner governs it again; what is over its limits is frozen.");

        orgs.MapGet("/{id:guid}/entitlements", UsageAsync).WithName("GetOrganizationEntitlements")
            .WithSummary("The organization's plan, limits and usage (admins and owners)");
        orgs.MapGet("/{id:guid}/subscription", BillingAsync).WithName("GetOrganizationSubscription")
            .WithSummary("The organization's subscription (owners)")
            .WithDescription("Like GET /billing/subscription.");
        orgs.MapPost("/{id:guid}/checkout-session", CheckoutAsync).WithName("CreateOrganizationCheckoutSession").RequireVerifiedEmail()
            .WithSummary("Start a Team subscription on the payment provider's checkout page (owners)")
            .WithDescription("Like POST /billing/checkout-session.");
        orgs.MapPost("/{id:guid}/branding/checkout-session", CheckoutBrandingAsync).WithName("CreateOrganizationBrandingCheckoutSession").RequireVerifiedEmail()
            .WithSummary("Subscribe to own branding on the payment provider's checkout page (owners)")
            .WithDescription("Like POST /billing/branding/checkout-session, on top of Team.");
        orgs.MapPost("/{id:guid}/portal-session", PortalAsync).WithName("CreateOrganizationPortalSession")
            .WithSummary("Manage payment method, invoices and cancellation on the payment provider's portal (owners)")
            .WithDescription("404 before the first checkout.");
        return v1;
    }

    private static async Task<Ok<OrganizationListResponse>> ListAsync(ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(new OrganizationListResponse(
            [.. (await orgs.ListMineAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)).Select(OrganizationResponse.From)],
            orgs.IsAvailable));

    private static async Task<Created<OrganizationResponse>> CreateAsync(OrganizationRequest request, ClaimsPrincipal principal, OrganizationService orgs, HttpResponse response, CancellationToken cancellationToken)
    {
        var created = OrganizationResponse.From(await orgs.CreateAsync(principal.UserId(), request.Name, cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = ETags.Of(created);
        return TypedResults.Created($"{ApiV1.BasePath}/orgs/{created.Id}", created);
    }

    private static async Task<Ok<OrganizationResponse>> GetAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, HttpResponse response, CancellationToken cancellationToken)
    {
        var organization = OrganizationResponse.From(await orgs.GetAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = ETags.Of(organization);
        return TypedResults.Ok(organization);
    }

    private static async Task<Ok<OrganizationResponse>> RenameAsync(
        Guid id,
        [FromBody] OrganizationRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        OrganizationService orgs,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var organization = OrganizationResponse.From(await orgs.RenameAsync(principal.UserId(), id, request.Name, Precondition(ifMatch), cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = ETags.Of(organization);
        return TypedResults.Ok(organization);
    }

    private static async Task<NoContent> DeleteAsync(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        await orgs.DeleteAsync(principal.UserId(), id, Precondition(ifMatch), cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<OrganizationMemberListResponse>> MembersAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(OrganizationMemberListResponse.From(await orgs.MembersAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> SetMemberAsync(Guid id, Guid userId, OrganizationMemberRequest request, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        if (!OrganizationRoles.TryParse(request.Role, out var role))
        {
            throw Validation.Failed("role", "Use owner, admin or member.");
        }

        await orgs.SetMemberAsync(principal.UserId(), id, userId, role, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RemoveMemberAsync(Guid id, Guid userId, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        await orgs.RemoveMemberAsync(principal.UserId(), id, userId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<OrganizationGroupListResponse>> GroupsAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(OrganizationGroupListResponse.From(await orgs.GroupsAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> AddGroupAsync(Guid id, Guid groupId, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        await orgs.AddGroupAsync(principal.UserId(), id, groupId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RemoveGroupAsync(Guid id, Guid groupId, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        await orgs.RemoveGroupAsync(principal.UserId(), id, groupId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<EntitlementsResponse>> UsageAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken)
    {
        var (entitlements, usage) = await orgs.UsageAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(EntitlementsResponse.From(entitlements, usage));
    }

    private static async Task<Ok<BillingResponse>> BillingAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(BillingResponse.From(await orgs.BillingAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<HostedPageResponse>> CheckoutAsync(Guid id, CheckoutSessionRequest request, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await orgs.CheckoutAsync(principal.UserId(), id, request.ParseInterval(), cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<HostedPageResponse>> CheckoutBrandingAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await orgs.CheckoutBrandingAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<HostedPageResponse>> PortalAsync(Guid id, ClaimsPrincipal principal, OrganizationService orgs, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await orgs.PortalAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static Action<OrganizationView> Precondition(string? ifMatch) =>
        current => ETags.Require(ifMatch, ETags.Of(OrganizationResponse.From(current)), ETagSource);
}
