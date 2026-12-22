using SCalenderPlus.Api.Administration;
using SCalenderPlus.Api.Auditing;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Billing;
using SCalenderPlus.Api.Bookings;
using SCalenderPlus.Api.Branding;
using SCalenderPlus.Api.CalDav;
using SCalenderPlus.Api.Calendars;
using SCalenderPlus.Api.Embed;
using SCalenderPlus.Api.Entitlements;
using SCalenderPlus.Api.Events;
using SCalenderPlus.Api.Feeds;
using SCalenderPlus.Api.Groups;
using SCalenderPlus.Api.Notifications;
using SCalenderPlus.Api.Organizations;
using SCalenderPlus.Api.Webhooks;
using SCalenderPlus.Api.WebImport;

namespace SCalenderPlus.Api.Hosting;

/// <summary>
/// The versioned public API (docs/architecture/api.md §1): every resource endpoint is mapped below
/// <see cref="BasePath"/> through <see cref="MapApiV1"/>. Feature modules add their endpoints to the group,
/// e.g. <c>group.MapGroupEndpoints()</c>; the group carries the conventions shared by all v1 operations:
/// authentication is required unless an endpoint opts out with <c>AllowAnonymous()</c>, and API tokens are refused
/// unless it names their scope with <c>RequireScope()</c> (secure by default).
/// </summary>
internal static class ApiV1
{
    public const string BasePath = "/api/v1";

    public static RouteGroupBuilder MapApiV1(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(BasePath).RequireAuthorization();

        group.MapAuthEndpoints();
        group.MapMeEndpoints();
        group.MapApiTokenEndpoints();
        group.MapGroupEndpoints();
        group.MapInviteEndpoints();
        group.MapCalendarEndpoints();
        group.MapEventEndpoints();
        group.MapBookingEndpoints();
        group.MapChangeEndpoints();
        group.MapAvailabilityEndpoints();
        group.MapEventFilterEndpoints();
        group.MapEntitlementEndpoints();
        group.MapWebhookEndpoints();
        group.MapEmbedEndpoints();
        group.MapBillingEndpoints();
        group.MapFeedTokenEndpoints();
        group.MapAdminEndpoints();
        group.MapNotificationEndpoints();
        group.MapWebImportEndpoints();
        group.MapAppPasswordEndpoints();
        group.MapCalDavConnectionEndpoints();
        group.MapAuditEndpoints();
        group.MapOrganizationEndpoints();
        group.MapBrandEndpoints();

        return group;
    }
}
