using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Api.RateLimiting;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.CalDav;

namespace SCalendarPlus.Api.CalDav;

/// <summary>
/// <c>/api/v1/caldav-connections</c> and <c>/api/v1/caldav-links</c>: my accounts on external CalDAV servers and the
/// calendars linked from them (<see cref="CalDavConnectionService"/>); the worker syncs.
/// </summary>
internal static class CalDavConnectionEndpoints
{
    public static void MapCalDavConnectionEndpoints(this RouteGroupBuilder v1)
    {
        var connections = v1.MapGroup("/caldav-connections").WithTags("CalDAV");
        connections.MapGet(string.Empty, ListAsync).WithName("ListCalDavConnections")
            .WithSummary("My accounts on external calendar servers, with their linked calendars")
            .WithDescription("Passwords are never returned.");
        connections.MapPost(string.Empty, CreateAsync).WithName("CreateCalDavConnection")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Connect an account on an external calendar server")
            .WithDescription("Signs in first; when that fails: 422 caldav_failed with reason (access_denied, not_caldav, unreachable, timeout, blocked_address, redirect, http_error, too_large). The password is stored encrypted. The same account again or more than 10: 409 conflict. Needs a verified email.");
        connections.MapPatch("/{id:guid}", UpdateAsync).WithName("UpdateCalDavConnection")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .Accepts<UpdateCalDavConnectionRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Rename an account or enter its new password (JSON Merge Patch)")
            .WithDescription("Absent or null members stay unchanged. A new password is tried first (422 caldav_failed) and resumes the sync.");
        connections.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteCalDavConnection")
            .WithSummary("Disconnect an account")
            .WithDescription("Deletes the stored password and ends all syncs with it. Events stay where they are, on both sides.");
        connections.MapGet("/{id:guid}/calendars", CalendarsAsync).WithName("ListRemoteCalendars")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("The calendars the account has now (asks the server)")
            .WithDescription("Failures: 422 caldav_failed with reason, as when connecting.");
        connections.MapPost("/{id:guid}/links", LinkAsync).WithName("CreateCalDavLink")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Link one of the account's calendars")
            .WithDescription("two_way and pull_only sync it with a calendar I manage (calendarId) and queue the first sync; live_only is for booking pages and never copies its events. Events with permissions of their own are not sent unless sendRestricted. two_way on the Free plan: 402 plan_limit_reached; either calendar linked already: 409 conflict; frozen: 409 calendar_frozen.");
        var links = v1.MapGroup("/caldav-links").WithTags("CalDAV");
        links.MapPatch("/{id:guid}", UpdateLinkAsync).WithName("UpdateCalDavLink")
            .RequireVerifiedEmail()
            .Accepts<UpdateCalDavLinkRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Change the direction of a synced calendar (JSON Merge Patch)")
            .WithDescription("Absent or null members stay unchanged. live_only cannot be changed to or from.");
        links.MapPost("/{id:guid}/sync", SyncAsync).WithName("SyncCalDavLink")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Sync now")
            .WithDescription("Queues a sync and answers 202; lastRunAt changes when it is done. confirmDeletions=true also deletes the pendingDeletions events that disappeared on the other server. live_only or needsReconnect: 409 conflict.");
        links.MapDelete("/{id:guid}", UnlinkAsync).WithName("DeleteCalDavLink")
            .WithSummary("Unlink a calendar")
            .WithDescription("Ends the sync. Events stay where they are, on both sides.");
    }

    private static async Task<Ok<CalDavConnectionListResponse>> ListAsync(ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken) =>
        TypedResults.Ok(new CalDavConnectionListResponse([.. (await connections.ListAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)).Select(CalDavConnectionResponse.From)]));

    private static async Task<Created<CalDavConnectionResponse>> CreateAsync(CreateCalDavConnectionRequest request, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken)
    {
        var view = await connections.CreateAsync(principal.UserId(), request.Name, request.ServerUrl, request.Username, request.Password, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{ApiV1.BasePath}/caldav-connections", CalDavConnectionResponse.From(view));
    }

    private static async Task<Ok<CalDavConnectionResponse>> UpdateAsync(Guid id, [FromBody] UpdateCalDavConnectionRequest request, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken) =>
        TypedResults.Ok(CalDavConnectionResponse.From(await connections.UpdateAsync(principal.UserId(), id, request.Name, request.Password, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> DeleteAsync(Guid id, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken)
    {
        await connections.DeleteAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<RemoteCalendarListResponse>> CalendarsAsync(Guid id, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken) =>
        TypedResults.Ok(new RemoteCalendarListResponse([.. (await connections.RemoteCalendarsAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false))
            .Select(c => new RemoteCalendarResponse(c.Url, c.Name, c.ReadOnly))]));

    private static async Task<Created<CalDavLinkResponse>> LinkAsync(Guid id, CreateCalDavLinkRequest request, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken)
    {
        var view = await connections.LinkAsync(principal.UserId(), id, request.Url, CalDavLinkModes.Parse(request.Mode), request.CalendarId, request.SendRestricted, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{ApiV1.BasePath}/caldav-connections", CalDavLinkResponse.From(view));
    }

    private static async Task<Ok<CalDavLinkResponse>> UpdateLinkAsync(Guid id, [FromBody] UpdateCalDavLinkRequest request, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken) =>
        TypedResults.Ok(CalDavLinkResponse.From(await connections.UpdateLinkAsync(principal.UserId(), id, request.Mode is null ? null : CalDavLinkModes.Parse(request.Mode), request.SendRestricted, cancellationToken).ConfigureAwait(false)));

    private static async Task<Accepted> SyncAsync(Guid id, [FromQuery] bool? confirmDeletions, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken)
    {
        await connections.SyncNowAsync(principal.UserId(), id, confirmDeletions ?? false, cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<NoContent> UnlinkAsync(Guid id, ClaimsPrincipal principal, CalDavConnectionService connections, CancellationToken cancellationToken)
    {
        await connections.UnlinkAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

/// <summary>Wire names of <see cref="CalDavLinkMode"/>.</summary>
internal static class CalDavLinkModes
{
    public static string Format(CalDavLinkMode mode) => mode switch
    {
        CalDavLinkMode.TwoWay => "two_way",
        CalDavLinkMode.PullOnly => "pull_only",
        _ => "live_only",
    };

    public static CalDavLinkMode Parse(string value) => value switch
    {
        "two_way" => CalDavLinkMode.TwoWay,
        "pull_only" => CalDavLinkMode.PullOnly,
        "live_only" => CalDavLinkMode.LiveOnly,
        _ => throw Validation.Failed("mode", "Use two_way, pull_only or live_only."),
    };
}

/// <summary>A linked calendar and the state of its sync.</summary>
/// <param name="Name">The remote calendar's name when it was linked.</param>
/// <param name="Mode"><c>two_way</c>, <c>pull_only</c> (remote changes only) or <c>live_only</c> (never copied, for booking pages).</param>
/// <param name="CalendarId">The synced calendar; null for <c>live_only</c>.</param>
/// <param name="LastError">
/// Why the last sync failed or what it left out, null when all is well: the reasons of <c>caldav_failed</c>, or
/// <c>forbidden</c>, <c>calendar_gone</c>, <c>calendar_frozen</c>, <c>lost_access</c>, <c>plan_read_only</c>, <c>many_deletions</c>.
/// </param>
/// <param name="PendingDeletions">Events that disappeared on the other server and are deleted here only after a confirmation.</param>
/// <param name="EventCount">Synced events.</param>
/// <param name="SkippedCount">Events that cannot be synced, e.g. unsupported recurrence rules.</param>
/// <param name="BookingPageCount">Booking pages that store their appointments only there; they offer no times once it is unlinked.</param>
public sealed record CalDavLinkResponse(
    Guid Id,
    Uri Url,
    string Name,
    string Mode,
    Guid? CalendarId,
    bool SendRestricted,
    DateTimeOffset? LastRunAt,
    DateTimeOffset? LastSuccessAt,
    string? LastError,
    int PendingDeletions,
    int EventCount,
    int SkippedCount,
    int BookingPageCount)
{
    public static CalDavLinkResponse From(CalDavLinkView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var l = view.Link;
        return new CalDavLinkResponse(l.Id, new Uri(l.Url), l.Name, CalDavLinkModes.Format(l.Mode), l.CalendarId, l.SendRestricted, l.LastRunAt?.ToDateTimeOffset(), l.LastSuccessAt?.ToDateTimeOffset(), l.LastError, l.PendingDeletions, view.EventCount, view.SkippedCount, view.BookingPageCount);
    }
}

/// <param name="NeedsReconnect">The server refused the stored password; nothing is synced until a new one is entered.</param>
public sealed record CalDavConnectionResponse(Guid Id, string Name, Uri ServerUrl, string Username, bool NeedsReconnect, IReadOnlyList<CalDavLinkResponse> Links, DateTimeOffset CreatedAt)
{
    public static CalDavConnectionResponse From(CalDavConnectionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var c = view.Connection;
        return new CalDavConnectionResponse(c.Id, c.Name, new Uri(c.ServerUrl), c.Username, c.NeedsReconnect, [.. view.Links.Select(CalDavLinkResponse.From)], c.CreatedAt.ToDateTimeOffset());
    }
}

public sealed record CalDavConnectionListResponse(IReadOnlyList<CalDavConnectionResponse> Items);

/// <param name="Url">Identifies the calendar when linking it.</param>
public sealed record RemoteCalendarResponse(Uri Url, string Name, bool ReadOnly);

public sealed record RemoteCalendarListResponse(IReadOnlyList<RemoteCalendarResponse> Items);

public sealed class CreateCalDavConnectionRequest
{
    /// <summary>What I call the account; absent = the host of the server.</summary>
    [StringLength(CalDavConnection.NameMaxLength)]
    public string? Name { get; init; }

    /// <summary>The server's address as the provider documents it (https).</summary>
    [Required]
    [StringLength(CalDavConnection.UrlMaxLength)]
    public string ServerUrl { get; init; } = string.Empty;

    [Required]
    [StringLength(CalDavConnection.UsernameMaxLength)]
    public string Username { get; init; } = string.Empty;

    /// <summary>With two-factor sign-in at the provider: an app-specific password.</summary>
    [Required]
    [StringLength(CalDavConnection.PasswordMaxLength)]
    public string Password { get; init; } = string.Empty;
}

public sealed class UpdateCalDavConnectionRequest
{
    [StringLength(CalDavConnection.NameMaxLength)]
    public string? Name { get; init; }

    [StringLength(CalDavConnection.PasswordMaxLength)]
    public string? Password { get; init; }
}

public sealed class CreateCalDavLinkRequest
{
    /// <summary><c>url</c> of one of the account's calendars.</summary>
    [Required]
    [StringLength(CalDavConnection.UrlMaxLength)]
    public string Url { get; init; } = string.Empty;

    /// <summary><c>two_way</c>, <c>pull_only</c> or <c>live_only</c>.</summary>
    [Required]
    public string Mode { get; init; } = string.Empty;

    /// <summary>A calendar I manage; required unless <c>live_only</c>.</summary>
    public Guid? CalendarId { get; init; }

    /// <summary>Also send events with permissions of their own; everyone who sees the calendar on the other server sees them there.</summary>
    public bool SendRestricted { get; init; }
}

public sealed class UpdateCalDavLinkRequest
{
    /// <summary><c>two_way</c> or <c>pull_only</c>.</summary>
    public string? Mode { get; init; }

    public bool? SendRestricted { get; init; }
}
