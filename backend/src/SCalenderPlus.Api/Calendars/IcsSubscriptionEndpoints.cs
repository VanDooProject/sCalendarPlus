using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Core.Calendars;

namespace SCalenderPlus.Api.Calendars;

/// <summary>
/// Subscriptions of a calendar to external <c>.ics</c> URLs (api.md "ICS subscriptions", <see cref="IcsSubscriptionService"/>):
/// calendar managers preview, add, change, sync and remove them; the worker imports.
/// </summary>
internal static class IcsSubscriptionEndpoints
{
    public static RouteGroupBuilder MapIcsSubscriptionEndpoints(this RouteGroupBuilder calendars, RouteGroupBuilder v1)
    {
        calendars.MapGet("/{id:guid}/ics-subscriptions", ListAsync).WithName("ListIcsSubscriptions")
            .WithSummary("External calendars this calendar subscribes to (manage)")
            .WithDescription("Ordered by creation, with the state of the last sync. Only the host of each URL is returned (the URL is often a secret). Below manage: 403; no level: 404.");
        calendars.MapPost("/{id:guid}/ics-subscriptions/preview", PreviewAsync).WithName("PreviewIcsSubscription")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Load an external calendar and report what subscribing would import (manage; stores nothing)")
            .WithDescription("Same report as ics-upload with dryRun=true. The URL cannot be loaded: 422 ics_fetch_failed with reason (unreachable, timeout, blocked_address, redirect, access_denied, not_found, http_error, too_large); its content: 422 ics_invalid, ics_too_many_events or ics_too_complex. Needs a verified email.");
        calendars.MapPost("/{id:guid}/ics-subscriptions", CreateAsync).WithName("CreateIcsSubscription")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Subscribe the calendar to an external .ics URL (manage)")
            .WithDescription("url: http(s) or webcal, without credentials. The first sync is queued at once, later ones every intervalMinutes (at least minIntervalMinutes of the list). Counts against ics_subscriptions of the owner's plan (402 plan_limit_reached). Frozen calendars: 409 calendar_frozen; the same URL again: 409 conflict. Needs a verified email.");
        var subscriptions = v1.MapGroup("/ics-subscriptions").WithTags(CalendarEndpoints.Tag);
        subscriptions.MapPatch("/{id:guid}", UpdateAsync).WithName("UpdateIcsSubscription")
            .RequireVerifiedEmail()
            .Accepts<UpdateIcsSubscriptionRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Rename, reschedule, pause or resume a subscription (manage; JSON Merge Patch)")
            .WithDescription("Absent or null members stay unchanged. Resuming (enabled: true) syncs at once and makes the caller the creator of events imported from then on.");
        subscriptions.MapPost("/{id:guid}/sync", SyncAsync).WithName("SyncIcsSubscription")
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Sync now (manage)")
            .WithDescription("Queues a sync and answers 202; lastRunAt changes when it is done. Paused: 409 conflict.");
        subscriptions.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteIcsSubscription")
            .WithSummary("Unsubscribe (manage)")
            .WithDescription("Deletes the imported events too, except those edited or moved here; keepEvents=true keeps all of them.");
        return calendars;
    }

    private static async Task<Ok<IcsSubscriptionListResponse>> ListAsync(Guid id, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken)
    {
        var list = await subscriptions.ListAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new IcsSubscriptionListResponse([.. list.Items.Select(IcsSubscriptionResponse.From)], list.MinIntervalMinutes));
    }

    private static async Task<Ok<IcsUploadResponse>> PreviewAsync(Guid id, PreviewIcsSubscriptionRequest request, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken) =>
        TypedResults.Ok(IcsUploadResponse.From(await subscriptions.PreviewAsync(principal.UserId(), id, request.Url, cancellationToken).ConfigureAwait(false)));

    private static async Task<Created<IcsSubscriptionResponse>> CreateAsync(Guid id, CreateIcsSubscriptionRequest request, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken)
    {
        var view = await subscriptions.CreateAsync(principal.UserId(), id, request.Url, request.Name, request.IntervalMinutes, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{ApiV1.BasePath}/calendars/{id}/ics-subscriptions", IcsSubscriptionResponse.From(view));
    }

    private static async Task<Ok<IcsSubscriptionResponse>> UpdateAsync(Guid id, [FromBody] UpdateIcsSubscriptionRequest request, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken) =>
        TypedResults.Ok(IcsSubscriptionResponse.From(await subscriptions.UpdateAsync(
            principal.UserId(),
            id,
            new IcsSubscriptionChanges(request.Name, request.IntervalMinutes, request.Enabled),
            cancellationToken).ConfigureAwait(false)));

    private static async Task<Accepted> SyncAsync(Guid id, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken)
    {
        await subscriptions.SyncNowAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<NoContent> DeleteAsync(Guid id, [FromQuery] bool? keepEvents, ClaimsPrincipal principal, IcsSubscriptionService subscriptions, CancellationToken cancellationToken)
    {
        await subscriptions.DeleteAsync(principal.UserId(), id, keepEvents ?? false, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

/// <summary>A subscription to an external calendar.</summary>
/// <param name="Host">Host of the URL; the URL itself is never returned.</param>
/// <param name="IntervalMinutes">Wanted interval; a higher minimum of the plan applies on top.</param>
/// <param name="Enabled">False: paused by a manager, or by the app after days of failures or when its creator can no longer manage the calendar.</param>
/// <param name="LastRunAt">Last attempt; null = the first sync has not run yet.</param>
/// <param name="LastError">
/// Why the last attempt failed, null after a success: <c>unreachable</c>, <c>timeout</c>, <c>blocked_address</c>,
/// <c>redirect</c>, <c>access_denied</c>, <c>not_found</c>, <c>http_error</c>, <c>too_large</c>, <c>not_ics</c>,
/// <c>too_many_events</c>, <c>too_complex</c>, <c>calendar_frozen</c>, <c>creator_lost_access</c>.
/// </param>
/// <param name="NextRunAt">Null while paused.</param>
/// <param name="EventCount">Imported events that exist now.</param>
public sealed record IcsSubscriptionResponse(
    Guid Id,
    Guid CalendarId,
    string Name,
    string Host,
    int IntervalMinutes,
    bool Enabled,
    DateTimeOffset? LastRunAt,
    DateTimeOffset? LastSuccessAt,
    string? LastError,
    DateTimeOffset? NextRunAt,
    int EventCount,
    Guid CreatedBy,
    DateTimeOffset CreatedAt)
{
    public static IcsSubscriptionResponse From(IcsSubscriptionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var s = view.Subscription;
        return new IcsSubscriptionResponse(
            s.Id,
            s.CalendarId,
            s.Name,
            new Uri(s.Url).Host,
            s.IntervalMinutes,
            s.Enabled,
            s.LastRunAt?.ToDateTimeOffset(),
            s.LastSuccessAt?.ToDateTimeOffset(),
            s.LastError,
            s.Enabled ? s.NextRunAt.ToDateTimeOffset() : null,
            view.EventCount,
            s.CreatedBy,
            s.CreatedAt.ToDateTimeOffset());
    }
}

/// <param name="MinIntervalMinutes">Shortest <c>intervalMinutes</c> the calendar's plan allows.</param>
public sealed record IcsSubscriptionListResponse(IReadOnlyList<IcsSubscriptionResponse> Items, int MinIntervalMinutes);

public sealed class PreviewIcsSubscriptionRequest
{
    /// <summary>Address of the calendar (https, http or webcal; at most 2,000 characters).</summary>
    [Required]
    [StringLength(IcsSubscription.UrlMaxLength)]
    public string Url { get; init; } = string.Empty;
}

public sealed class CreateIcsSubscriptionRequest
{
    /// <summary>Address of the calendar (https, http or webcal; at most 2,000 characters).</summary>
    [Required]
    [StringLength(IcsSubscription.UrlMaxLength)]
    public string Url { get; init; } = string.Empty;

    /// <summary>What the managers call it (at most 100 characters); absent = the host of the URL.</summary>
    [StringLength(IcsSubscription.NameMaxLength)]
    public string? Name { get; init; }

    /// <summary>Absent = hourly, or the plan's minimum when that is longer.</summary>
    [Range(1, IcsSubscription.MaxIntervalMinutes)]
    public int? IntervalMinutes { get; init; }
}

public sealed class UpdateIcsSubscriptionRequest
{
    [StringLength(IcsSubscription.NameMaxLength)]
    public string? Name { get; init; }

    [Range(1, IcsSubscription.MaxIntervalMinutes)]
    public int? IntervalMinutes { get; init; }

    /// <summary>False pauses, true resumes.</summary>
    public bool? Enabled { get; init; }
}
