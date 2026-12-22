using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Application.Entitlements;

namespace SCalendarPlus.Api.Entitlements;

/// <summary>
/// <c>GET /api/v1/me/entitlements</c>: the signed-in user's plan as a billing owner (docs/product/plans.md) — the
/// plan that governs their own calendars and the groups they bill — with its limits, their usage and the end of
/// the reverse trial. The server enforces the limits (<see cref="IEntitlementService"/>); this is for showing them.
/// </summary>
internal static class EntitlementEndpoints
{
    public static RouteGroupBuilder MapEntitlementEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/me/entitlements", GetAsync).WithTags(MeEndpoints.Tag).WithName("GetMyEntitlements")
            .WithSummary("My plan, its limits and my usage")
            .WithDescription("plan: free, pro, team or selfhost. trialEndsAt: end of the reverse trial while it runs (plan pro, then free), else null. limits: null = unlimited. usage: live counts. The plan of a resource's owner governs it (a group's billing owner, a calendar's owner), so limits of shared resources may differ from mine.");
        v1.MapPut("/me/active-calendars", ChooseCalendarsAsync).WithTags(MeEndpoints.Tag).WithName("ChooseActiveCalendars")
            .WithSummary("Choose which calendars stay active when I have more than my plan allows")
            .WithDescription("The given calendars become active, remaining room goes to the others, the rest is frozen. 402 plan_limit_reached: more than the plan allows, nothing changed.");
        v1.MapPut("/me/active-groups", ChooseGroupsAsync).WithTags(MeEndpoints.Tag).WithName("ChooseActiveGroups")
            .WithSummary("Choose which groups stay active when I bill more than my plan allows")
            .WithDescription("Like PUT /me/active-calendars.");
        return v1;
    }

    private static async Task<NoContent> ChooseCalendarsAsync(ChooseActiveCalendarsRequest request, ClaimsPrincipal principal, PlanEnforcementService enforcement, CancellationToken cancellationToken)
    {
        await enforcement.ChooseCalendarsAsync(principal.UserId(), request.CalendarIds, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> ChooseGroupsAsync(ChooseActiveGroupsRequest request, ClaimsPrincipal principal, PlanEnforcementService enforcement, CancellationToken cancellationToken)
    {
        await enforcement.ChooseGroupsAsync(principal.UserId(), request.GroupIds, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<EntitlementsResponse>> GetAsync(
        ClaimsPrincipal principal,
        IEntitlementService entitlements,
        PlanUsageService usage,
        CancellationToken cancellationToken)
    {
        var userId = principal.UserId();
        return TypedResults.Ok(EntitlementsResponse.From(
            await entitlements.GetAsync(userId, cancellationToken).ConfigureAwait(false),
            await usage.GetAsync(userId, cancellationToken).ConfigureAwait(false)));
    }
}
