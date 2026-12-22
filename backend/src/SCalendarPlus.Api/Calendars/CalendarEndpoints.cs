using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.Users;

namespace SCalendarPlus.Api.Calendars;

/// <summary>
/// <c>/api/v1/calendars</c> (issue #41, docs/architecture/api.md §4): the calendars the signed-in user sees with
/// their effective level (<c>myLevel</c>, computed by the permission engine). Rules live in
/// <see cref="CalendarService"/> / <c>Core.Permissions.AccessPolicy</c>: level <c>none</c> → 404, too low → 403.
/// A calendar has an <c>ETag</c>; <c>PATCH</c> and <c>DELETE</c> require <c>If-Match</c> (like groups).
/// </summary>
internal static class CalendarEndpoints
{
    public const string Tag = "Calendars";
    private const string ETagSource = "GET /api/v1/calendars/{id}";

    public static RouteGroupBuilder MapCalendarEndpoints(this RouteGroupBuilder v1)
    {
        var calendars = v1.MapGroup("/calendars").WithTags(Tag);

        calendars.MapGet(string.Empty, ListAsync).WithName("ListCalendars").RequireScope(ApiScopes.CalendarsRead)
            .WithSummary("Calendars I see, with my level (cursor-paginated)")
            .WithDescription("Owned by me or one of my groups, or shared with me or my groups; ordered by creation. limit: 1–200 (default 50); cursor: nextCursor of the previous page.");
        calendars.MapPost(string.Empty, CreateAsync).WithName("CreateCalendar").RequireScope(ApiScopes.CalendarsWrite)
            .WithSummary("Create a personal calendar, or a group calendar (group admins and owners)")
            .WithDescription("Counts against owned_calendars of the owner's plan (group calendars: the group's billing owner) → 402 plan_limit_reached. Group members below admin: 403; non-members: 404.");
        calendars.MapGet("/{id:guid}", GetAsync).WithName("GetCalendar").RequireScope(ApiScopes.CalendarsRead)
            .WithSummary("A calendar I see (with ETag)")
            .WithDescription("404 for calendars the caller has no level on (no existence leaks).");
        calendars.MapPatch("/{id:guid}", UpdateAsync).WithName("UpdateCalendar").RequireScope(ApiScopes.CalendarsWrite)
            .Accepts<UpdateCalendarRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Change name, color, time zone, permission settings or role defaults (manage; JSON Merge Patch, requires If-Match)")
            .WithDescription("Absent or null members stay unchanged; an empty description removes it. Below manage: 403. Role defaults never above the caller's level; a change that would take away the caller's own manage level is 409 permission_self_lockout. Lowering role defaults revokes the individual event shares (user overrides above the new level) of the members who lose level, unless revokeEventShares=false. Frozen calendars: 409 calendar_frozen. If-Match: the ETag of GET /calendars/{id} (or *).");
        calendars.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteCalendar").RequireScope(ApiScopes.CalendarsWrite)
            .WithSummary("Delete the calendar with its grants (owners only, requires If-Match)");
        calendars.MapPost("/{id:guid}/transfer", TransferAsync).WithName("TransferCalendar")
            .WithSummary("Hand the calendar to a group I administer, or take a group's calendar over (owners only, requires If-Match)")
            .WithDescription("groupId: a group where the caller is admin or owner (below: 403, not a member: 404); null or absent: the caller becomes the owner. Events, their permission overrides and the grants stay. keepGroupAccess (default true) turns the former group's role defaults into grants; false takes its members' access and their individual event shares away. The new owner's plan applies at once: without a free calendar slot 409 transfer_would_freeze (limit, plan) unless acceptFreeze is true, then the calendar is frozen; a frozen calendar thaws when there is room. The current owner again: 400.");
        calendars.MapGrantEndpoints();
        calendars.MapPrefsEndpoints(v1);
        calendars.MapShareLinkEndpoints(v1);
        calendars.MapIcsUploadEndpoints();
        calendars.MapIcsSubscriptionEndpoints(v1);

        return calendars;
    }

    private static async Task<Ok<CalendarListResponse>> ListAsync(
        [FromQuery] int? limit,
        [FromQuery] string? cursor,
        ClaimsPrincipal principal,
        CalendarService calendars,
        CancellationToken cancellationToken)
    {
        var page = await calendars.ListMineAsync(principal.UserId(), PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new CalendarListResponse([.. page.Items.Select(CalendarResponse.From)], page.NextCursor));
    }

    private static async Task<Created<CalendarResponse>> CreateAsync(
        CreateCalendarRequest request,
        ClaimsPrincipal principal,
        CalendarService calendars,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await calendars.CreateAsync(
            principal.UserId(),
            new NewCalendar(
                request.Name,
                request.DefaultTimeZone,
                request.Description,
                request.Color,
                request.GroupId,
                request.GroupRoleDefaults?.Parse(),
                request.CreatorsManageOwnEvents,
                request.CreatorsMayShareExternally),
            cancellationToken).ConfigureAwait(false);
        var calendar = CalendarResponse.From(view);
        response.Headers.ETag = ETags.Of(calendar);
        return TypedResults.Created($"{ApiV1.BasePath}/calendars/{calendar.Id}", calendar);
    }

    private static async Task<Ok<CalendarResponse>> GetAsync(Guid id, ClaimsPrincipal principal, CalendarService calendars, HttpResponse response, CancellationToken cancellationToken)
    {
        var calendar = CalendarResponse.From(await calendars.GetAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = ETags.Of(calendar);
        return TypedResults.Ok(calendar);
    }

    private static async Task<Ok<CalendarResponse>> UpdateAsync(
        Guid id,
        [FromBody] UpdateCalendarRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        [FromQuery] bool? revokeEventShares,
        ClaimsPrincipal principal,
        CalendarService calendars,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var changes = new CalendarChanges(
            request.Name,
            request.Description,
            request.Color,
            request.DefaultTimeZone,
            request.CreatorsManageOwnEvents,
            request.CreatorsMayShareExternally,
            request.GroupRoleDefaults?.Parse());
        var view = await calendars.UpdateAsync(
            principal.UserId(),
            id,
            changes,
            current => ETags.Require(ifMatch, ETags.Of(CalendarResponse.From(current)), ETagSource),
            revokeEventShares ?? true,
            cancellationToken).ConfigureAwait(false);
        var calendar = CalendarResponse.From(view);
        response.Headers.ETag = ETags.Of(calendar);
        return TypedResults.Ok(calendar);
    }

    private static async Task<Ok<CalendarResponse>> TransferAsync(
        Guid id,
        TransferCalendarRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        CalendarTransferService transfers,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await transfers.TransferAsync(
            principal.UserId(),
            id,
            new CalendarTransfer(request.GroupId, request.GroupRoleDefaults?.Parse(), request.KeepGroupAccess ?? true, request.AcceptFreeze ?? false),
            current => ETags.Require(ifMatch, ETags.Of(CalendarResponse.From(current)), ETagSource),
            cancellationToken).ConfigureAwait(false);
        var calendar = CalendarResponse.From(view);
        response.Headers.ETag = ETags.Of(calendar);
        return TypedResults.Ok(calendar);
    }

    private static async Task<NoContent> DeleteAsync(
        Guid id,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        CalendarService calendars,
        CancellationToken cancellationToken)
    {
        await calendars.DeleteAsync(
            principal.UserId(),
            id,
            current => ETags.Require(ifMatch, ETags.Of(CalendarResponse.From(current)), ETagSource),
            cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
