using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Webhooks;
using SCalenderPlus.Core.Users;
using SCalenderPlus.Core.Webhooks;

namespace SCalenderPlus.Api.Webhooks;

/// <summary>The signed-in user's webhooks (api.md §7, <see cref="WebhookService"/>); the worker sends the messages.</summary>
internal static class WebhookEndpoints
{
    public static RouteGroupBuilder MapWebhookEndpoints(this RouteGroupBuilder v1)
    {
        var webhooks = v1.MapGroup("/webhooks").WithTags("Webhooks");
        webhooks.MapGet("/", ListAsync).WithName("ListWebhooks").RequireScope(ApiScopes.WebhooksWrite)
            .WithSummary("Your webhooks")
            .WithDescription("Ordered by creation. The signing secret is never returned again.");
        webhooks.MapPost("/", CreateAsync).WithName("CreateWebhook").RequireScope(ApiScopes.WebhooksWrite)
            .RequireVerifiedEmail()
            .WithSummary("Add a webhook")
            .WithDescription("Returns the signing secret once. calendarIds: 1 to 50 calendars you can see; events: event.created, event.updated, event.deleted, calendar.updated. url: https, default port, public host. Counts against webhooks of your plan (402 plan_limit_reached). Needs a verified email.");
        webhooks.MapPatch("/{id:guid}", UpdateAsync).WithName("UpdateWebhook").RequireScope(ApiScopes.WebhooksWrite)
            .RequireVerifiedEmail()
            .Accepts<UpdateWebhookRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Change a webhook or switch it on or off (JSON Merge Patch)")
            .WithDescription("Absent or null members stay unchanged. enabled: false drops what waits to be sent; enabled: true also resets the failures.");
        webhooks.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteWebhook").RequireScope(ApiScopes.WebhooksWrite)
            .WithSummary("Remove a webhook and its delivery log");
        webhooks.MapGet("/{id:guid}/deliveries", DeliveriesAsync).WithName("ListWebhookDeliveries").RequireScope(ApiScopes.WebhooksWrite)
            .WithSummary("The latest 100 deliveries, newest first")
            .WithDescription("Kept for 30 days. Pending ones are retried for 24 hours.");
        webhooks.MapPost("/{id:guid}/test", TestAsync).WithName("TestWebhook").RequireScope(ApiScopes.WebhooksWrite)
            .RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.ExternalFetch)
            .WithSummary("Send a ping")
            .WithDescription("Queues a message of type ping and answers 202 with its log entry; look at the deliveries for the result. Switched off or over the plan's limit: 409 conflict.");
        return v1;
    }

    private static async Task<Ok<WebhookListResponse>> ListAsync(ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken)
    {
        var list = await webhooks.ListAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WebhookListResponse([.. list.Items.Select(WebhookResponse.From)], list.Max));
    }

    private static async Task<Created<CreatedWebhookResponse>> CreateAsync(CreateWebhookRequest request, ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken)
    {
        var (webhook, secret) = await webhooks.CreateAsync(
            principal.UserId(),
            new WebhookInput(request.Name, request.Url, request.CalendarIds, request.Events, null),
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Created($"{ApiV1.BasePath}/webhooks", new CreatedWebhookResponse(WebhookResponse.From(webhook), secret));
    }

    private static async Task<Ok<WebhookResponse>> UpdateAsync(Guid id, [FromBody] UpdateWebhookRequest request, ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken) =>
        TypedResults.Ok(WebhookResponse.From(await webhooks.UpdateAsync(
            principal.UserId(),
            id,
            new WebhookInput(request.Name, request.Url, request.CalendarIds, request.Events, request.Enabled),
            cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> DeleteAsync(Guid id, ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken)
    {
        await webhooks.DeleteAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<WebhookDeliveryListResponse>> DeliveriesAsync(Guid id, ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken)
    {
        var deliveries = await webhooks.DeliveriesAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WebhookDeliveryListResponse([.. deliveries.Select(WebhookDeliveryResponse.From)]));
    }

    private static async Task<Accepted<WebhookDeliveryResponse>> TestAsync(Guid id, ClaimsPrincipal principal, WebhookService webhooks, CancellationToken cancellationToken) =>
        TypedResults.Accepted((string?)null, WebhookDeliveryResponse.From(await webhooks.TestAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));
}

/// <summary>A webhook of the signed-in user.</summary>
/// <param name="CalendarIds">Watched calendars; may include deleted ones and ones you no longer see (nothing is sent for them).</param>
/// <param name="DisabledByFailures">Switched off by the app after 50 failed attempts in a row.</param>
/// <param name="OverLimit">Not used, because your plan allows fewer webhooks (the oldest ones work).</param>
/// <param name="FailureCount">Failed attempts since the last success.</param>
/// <param name="NextAttemptAt">After a failure: when sending is tried again.</param>
public sealed record WebhookResponse(
    Guid Id,
    string Name,
    string Url,
    IReadOnlyList<Guid> CalendarIds,
    IReadOnlyList<string> Events,
    bool Enabled,
    bool DisabledByFailures,
    bool OverLimit,
    int FailureCount,
    DateTimeOffset? NextAttemptAt,
    DateTimeOffset CreatedAt)
{
    public static WebhookResponse From(WebhookView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var w = view.Webhook;
        return new WebhookResponse(w.Id, w.Name, w.Url, w.CalendarIds, w.Events, w.DisabledAt is null, w.DisabledByFailures, view.OverLimit, w.FailureCount, w.NextAttemptAt?.ToDateTimeOffset(), w.CreatedAt.ToDateTimeOffset());
    }
}

/// <param name="Max">How many webhooks your plan allows; null = unlimited.</param>
public sealed record WebhookListResponse(IReadOnlyList<WebhookResponse> Items, int? Max);

/// <param name="Secret">Signs every message (<c>Scal-Signature</c>). Shown only here.</param>
public sealed record CreatedWebhookResponse(WebhookResponse Webhook, string Secret);

/// <summary>An entry of the delivery log.</summary>
/// <param name="Id">The <c>id</c> of the message (also in <c>Scal-Delivery</c>).</param>
/// <param name="Type"><c>event.created</c>, <c>event.updated</c>, <c>event.deleted</c>, <c>calendar.updated</c> or <c>ping</c>.</param>
/// <param name="Status"><c>pending</c>, <c>succeeded</c> or <c>failed</c> (given up).</param>
/// <param name="ResponseCode">HTTP status of the last attempt.</param>
/// <param name="Error">
/// Why the last attempt failed: <c>unreachable</c>, <c>timeout</c>, <c>blocked_address</c>, <c>http_error</c>,
/// <c>disabled</c> (switched off before it was sent) or <c>secret_unreadable</c>.
/// </param>
public sealed record WebhookDeliveryResponse(
    Guid Id,
    string Type,
    Guid? CalendarId,
    Guid? EventId,
    string Status,
    int Attempts,
    int? ResponseCode,
    string? Error,
    DateTimeOffset OccurredAt,
    DateTimeOffset? LastAttemptAt)
{
    public static WebhookDeliveryResponse From(WebhookDelivery d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var status = d.Status switch
        {
            WebhookDeliveryStatus.Succeeded => "succeeded",
            WebhookDeliveryStatus.Failed => "failed",
            _ => "pending",
        };
        return new WebhookDeliveryResponse(d.Id, d.Type, d.CalendarId, d.EventId, status, d.Attempts, d.ResponseCode, d.Error, d.OccurredAt.ToDateTimeOffset(), d.LastAttemptAt?.ToDateTimeOffset());
    }
}

public sealed record WebhookDeliveryListResponse(IReadOnlyList<WebhookDeliveryResponse> Items);

public sealed class CreateWebhookRequest
{
    /// <summary>At most 100 characters; absent = the host of the URL.</summary>
    [StringLength(Webhook.NameMaxLength)]
    public string? Name { get; init; }

    [Required]
    [StringLength(Webhook.UrlMaxLength)]
    public string Url { get; init; } = string.Empty;

    /// <summary>1 to 50 calendars you can see.</summary>
    [Required]
    public IReadOnlyList<Guid> CalendarIds { get; init; } = [];

    /// <summary><c>event.created</c>, <c>event.updated</c>, <c>event.deleted</c>, <c>calendar.updated</c>; at least one.</summary>
    [Required]
    public IReadOnlyList<string> Events { get; init; } = [];
}

public sealed class UpdateWebhookRequest
{
    [StringLength(Webhook.NameMaxLength)]
    public string? Name { get; init; }

    [StringLength(Webhook.UrlMaxLength)]
    public string? Url { get; init; }

    public IReadOnlyList<Guid>? CalendarIds { get; init; }

    public IReadOnlyList<string>? Events { get; init; }

    /// <summary>False switches off, true switches on again.</summary>
    public bool? Enabled { get; init; }
}
