using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.RateLimiting;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.Administration;

namespace SCalendarPlus.Api.Administration;

/// <summary>The admin console (api.md "Administration"), guarded by <see cref="AdminEndpointFilter"/>, and the public abuse report.</summary>
internal static class AdminEndpoints
{
    public const string Tag = "Administration";

    public static void MapAdminEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/abuse-reports", CreateReportAsync).WithTags(Tag).WithName("CreateAbuseReport")
            .AllowAnonymous().RequireRateLimiting(RateLimitingSetup.AbuseReport)
            .WithSummary("Report a publicly shared calendar or a booking page")
            .WithDescription("url: the address of the share link or booking page. 404 when no active one has it. Stored without the address and without the sender's IP; details and email are deleted when an admin resolves the report.");

        var admin = v1.MapGroup("/admin").WithTags(Tag).AddEndpointFilter<AdminEndpointFilter>();
        admin.MapGet("/overview", OverviewAsync).WithName("GetAdminOverview")
            .WithSummary("Numbers of the instance")
            .WithDescription("All /admin operations need a session of an admin (404 for everybody else) with two-factor authentication (403 two_factor_required).");
        admin.MapGet("/users", ListUsersAsync).WithName("AdminListUsers")
            .WithSummary("Accounts, newest first (cursor-paginated)")
            .WithDescription("search matches parts of email address and name.");
        admin.MapGet("/users/{id:guid}", GetUserAsync).WithName("AdminGetUser")
            .WithSummary("An account with its plan and the numbers of what it owns");
        admin.MapPost("/users/{id:guid}/suspend", SuspendAsync).WithName("AdminSuspendUser")
            .WithSummary("Suspend an account (idempotent)")
            .WithDescription("No sign-in, sessions end within a minute, feeds and share links of the account answer 404. Nothing is deleted. Admins: 409.");
        admin.MapPost("/users/{id:guid}/unsuspend", UnsuspendAsync).WithName("AdminUnsuspendUser")
            .WithSummary("Lift a suspension (idempotent)")
            .WithDescription("Feeds and share links work again.");
        admin.MapGet("/organizations", ListOrganizationsAsync).WithName("AdminListOrganizations")
            .WithSummary("Organizations, newest first (cursor-paginated)")
            .WithDescription("search matches parts of the name.");
        admin.MapGet("/organizations/{id:guid}", GetOrganizationAsync).WithName("AdminGetOrganization")
            .WithSummary("An organization with its plan and owners");
        admin.MapPlanGrants();
        admin.MapGet("/abuse-reports", ListReportsAsync).WithName("AdminListAbuseReports")
            .WithSummary("Open reports, oldest first; with resolved=true the resolved ones, newest first");
        admin.MapPost("/abuse-reports/{id:guid}/resolve", ResolveReportAsync).WithName("AdminResolveAbuseReport")
            .WithSummary("Dismiss a report or take the share link or booking page down")
            .WithDescription("taken_down revokes the link, or switches the booking page off for good, and closes all open reports about it. Already resolved: 409.");
        admin.MapGet("/features", ListFeaturesAsync).WithName("AdminListFeatures")
            .WithSummary("Feature switches");
        admin.MapPut("/features/{key}", SetFeatureAsync).WithName("AdminSetFeature")
            .WithSummary("Switch a feature on or off")
            .WithDescription("Applies at once. Switched-off features answer 403 feature_disabled. Features set by the deployment: 409.");
    }

    private static async Task<Accepted> CreateReportAsync(CreateAbuseReportRequest request, AbuseReportService reports, CancellationToken cancellationToken)
    {
        var reason = request.Reason switch
        {
            "spam" => AbuseReason.Spam,
            "phishing" => AbuseReason.Phishing,
            "illegal" => AbuseReason.Illegal,
            "other" => AbuseReason.Other,
            _ => throw Validation.Failed("reason", "Use spam, phishing, illegal or other."),
        };
        await reports.CreateAsync(request.Url, reason, request.Details, request.Email, cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Ok<AdminOverviewResponse>> OverviewAsync(AdminService admin, CancellationToken cancellationToken)
    {
        var o = await admin.OverviewAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AdminOverviewResponse(o.Users, o.NewUsers, o.SuspendedUsers, o.OpenAbuseReports));
    }

    private static async Task<Ok<AdminUserListResponse>> ListUsersAsync(
        [FromQuery] string? search, [FromQuery] bool? suspended, [FromQuery] int? limit, [FromQuery] string? cursor, IUserAdministration users, CancellationToken cancellationToken)
    {
        var page = await users.SearchAsync(search, suspended ?? false, PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AdminUserListResponse([.. page.Items.Select(AdminUserResponse.From)], page.NextCursor));
    }

    private static async Task<Ok<AdminUserDetailsResponse>> GetUserAsync(Guid id, AdminService admin, CancellationToken cancellationToken)
    {
        var d = await admin.GetUserAsync(id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AdminUserDetailsResponse(
            AdminUserResponse.From(d.User), d.Plan.ToString().ToLowerInvariant(), d.Calendars, d.OwnedGroups, d.Memberships, d.ActiveShareLinks));
    }

    private static async Task<Ok<AdminUserResponse>> SuspendAsync(Guid id, SuspendUserRequest request, AdminService admin, CancellationToken cancellationToken) =>
        TypedResults.Ok(AdminUserResponse.From(await admin.SuspendAsync(id, request.Reason, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<AdminUserResponse>> UnsuspendAsync(Guid id, AdminService admin, CancellationToken cancellationToken) =>
        TypedResults.Ok(AdminUserResponse.From(await admin.UnsuspendAsync(id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<AdminOrganizationListResponse>> ListOrganizationsAsync(
        [FromQuery] string? search, [FromQuery] int? limit, [FromQuery] string? cursor, OrganizationAdministration organizations, CancellationToken cancellationToken)
    {
        var page = await organizations.SearchAsync(search, PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AdminOrganizationListResponse([.. page.Items.Select(AdminOrganizationResponse.From)], page.NextCursor));
    }

    private static async Task<Ok<AdminOrganizationDetailsResponse>> GetOrganizationAsync(Guid id, OrganizationAdministration organizations, CancellationToken cancellationToken)
    {
        var d = await organizations.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AdminOrganizationDetailsResponse(
            AdminOrganizationResponse.From(d.Organization), d.Plan.ToString().ToLowerInvariant(), [.. d.Owners.Select(o => new AdminOrganizationOwner(o.Id, o.Email, o.DisplayName))]));
    }

    private static async Task<Ok<AbuseReportListResponse>> ListReportsAsync(
        [FromQuery] bool? resolved, [FromQuery] int? limit, [FromQuery] string? cursor, AbuseReportService reports, BookingEmails links, CancellationToken cancellationToken)
    {
        var page = await reports.ListAsync(resolved ?? false, PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AbuseReportListResponse([.. page.Items.Select(v => AbuseReportResponse.From(v, links))], page.NextCursor));
    }

    private static async Task<Ok<AbuseReportResponse>> ResolveReportAsync(
        Guid id, ResolveAbuseReportRequest request, ClaimsPrincipal principal, AbuseReportService reports, BookingEmails links, CancellationToken cancellationToken)
    {
        var resolution = request.Resolution switch
        {
            "dismissed" => AbuseResolution.Dismissed,
            "taken_down" => AbuseResolution.TakenDown,
            _ => throw Validation.Failed("resolution", "Use dismissed or taken_down."),
        };
        return TypedResults.Ok(AbuseReportResponse.From(
            await reports.ResolveAsync(principal.UserId(), id, resolution, request.Note, cancellationToken).ConfigureAwait(false), links));
    }

    private static async Task<Ok<FeatureFlagListResponse>> ListFeaturesAsync(FeatureFlagService features, CancellationToken cancellationToken) =>
        TypedResults.Ok(new FeatureFlagListResponse([.. (await features.ListAsync(cancellationToken).ConfigureAwait(false)).Select(FeatureFlagResponse.From)]));

    private static async Task<Ok<FeatureFlagResponse>> SetFeatureAsync(
        string key, SetFeatureFlagRequest request, ClaimsPrincipal principal, FeatureFlagService features, CancellationToken cancellationToken) =>
        TypedResults.Ok(FeatureFlagResponse.From(
            await features.SetAsync(principal.UserId(), key, request.Enabled!.Value, cancellationToken).ConfigureAwait(false)));
}
