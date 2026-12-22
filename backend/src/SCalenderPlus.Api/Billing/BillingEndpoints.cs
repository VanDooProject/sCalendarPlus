using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Billing;

namespace SCalenderPlus.Api.Billing;

/// <param name="Plan"><c>pro</c> or <c>team</c>.</param>
/// <param name="Interval"><c>month</c> or <c>year</c>.</param>
/// <param name="Status"><c>trialing</c>, <c>active</c>, <c>past_due</c> (a payment failed and is retried; the plan stays), <c>unpaid</c>, <c>paused</c> or <c>canceled</c>.</param>
/// <param name="Seats">Paid seats (1 for Pro).</param>
/// <param name="CurrentPeriodEnd">Next renewal, or the end when <paramref name="CancelAt"/> is set.</param>
/// <param name="CancelAt">When a cancelled subscription ends; null while it renews.</param>
public sealed record SubscriptionResponse(string Plan, string Interval, string Status, int Seats, DateTimeOffset? CurrentPeriodEnd, DateTimeOffset? CancelAt)
{
    public static SubscriptionResponse From(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return new(
            EntitlementErrors.PlanName(subscription.Plan),
            subscription.Interval == BillingInterval.Year ? "year" : "month",
            subscription.Status == SubscriptionStatus.PastDue ? "past_due" : subscription.Status.ToString().ToLowerInvariant(),
            subscription.Seats,
            subscription.CurrentPeriodEnd?.ToDateTimeOffset(),
            subscription.CancelAt?.ToDateTimeOffset());
    }
}

/// <param name="Subscription">The current subscription, else the last one that ended; null if there never was one.</param>
/// <param name="CheckoutAvailable">A subscription can be started now.</param>
/// <param name="PortalAvailable">The customer portal can be opened.</param>
/// <param name="Grant">The plan is given by the operator without a subscription; null otherwise. There is no checkout meanwhile.</param>
public sealed record BillingResponse(SubscriptionResponse? Subscription, bool CheckoutAvailable, bool PortalAvailable, PlanGrantResponse? Grant)
{
    public static BillingResponse From(BillingOverview overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return new(
            overview.Subscription is null ? null : SubscriptionResponse.From(overview.Subscription),
            overview.CheckoutAvailable,
            overview.PortalAvailable,
            overview.Grant is null ? null : new(EntitlementErrors.PlanName(overview.Grant.Plan), overview.Grant.EndsAt?.ToDateTimeOffset()));
    }
}

/// <param name="Plan"><c>pro</c> or <c>team</c>.</param>
/// <param name="EndsAt">When it ends; null without a set end.</param>
public sealed record PlanGrantResponse(string Plan, DateTimeOffset? EndsAt);

/// <param name="Interval"><c>month</c> or <c>year</c>.</param>
public sealed record CheckoutSessionRequest([property: JsonRequired] string Interval)
{
    internal BillingInterval ParseInterval() => Interval switch
    {
        "month" => BillingInterval.Month,
        "year" => BillingInterval.Year,
        _ => throw Validation.Failed("interval", "Use month or year."),
    };
}

/// <param name="Url">Hosted page of the payment provider; send the browser there.</param>
public sealed record HostedPageResponse(Uri Url);

/// <summary>
/// <c>/api/v1/billing</c>: the signed-in user's Pro subscription. All answer 404 with <c>Billing__Provider=none</c>.
/// Plus the Stripe webhook, which is no part of the versioned api.
/// </summary>
internal static class BillingEndpoints
{
    public const string Tag = "Billing";

    /// <summary>Below <c>/api</c>, so the web proxy forwards it to the api.</summary>
    public const string StripeWebhookPath = "/api/billing/webhooks/stripe";

    /// <summary>Stripe's events are a few kilobytes; the largest (invoices with many lines) stay far below this.</summary>
    private const int WebhookMaxBytes = 1024 * 1024;

    public static RouteGroupBuilder MapBillingEndpoints(this RouteGroupBuilder v1)
    {
        var billing = v1.MapGroup("/billing").WithTags(Tag);
        billing.MapGet("/subscription", GetAsync).WithName("GetSubscription")
            .WithSummary("My subscription")
            .WithDescription("404 on instances without billing. The plan itself is in GET /me/entitlements.");
        billing.MapPost("/checkout-session", CheckoutAsync).WithName("CreateCheckoutSession").RequireVerifiedEmail()
            .WithSummary("Start a Pro subscription on the payment provider's checkout page")
            .WithDescription("The plan changes when the provider reports the payment, usually seconds after the browser returns to /settings/billing?checkout=success. 409 subscription_exists: use the portal. 503: the provider is unreachable or not set up.");
        billing.MapPost("/portal-session", PortalAsync).WithName("CreatePortalSession")
            .WithSummary("Manage payment method, invoices and cancellation on the payment provider's portal")
            .WithDescription("404 before the first checkout.");
        return v1;
    }

    /// <summary>
    /// The endpoint Stripe calls: authenticated by its signature, so without session, CSRF header and documentation.
    /// Any failure answers 5xx, and Stripe repeats the event.
    /// </summary>
    public static void MapStripeWebhook(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(StripeWebhookPath, WebhookAsync).AllowAnonymous().DisableCsrfProtection().ExcludeFromDescription()
            .WithMetadata(new RequestSizeLimitAttribute(WebhookMaxBytes));

    private static async Task<Ok<BillingResponse>> GetAsync(ClaimsPrincipal principal, BillingService billing, CancellationToken cancellationToken) =>
        TypedResults.Ok(BillingResponse.From(await billing.GetAsync(BillingAccount.User(principal.UserId()), cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<HostedPageResponse>> CheckoutAsync(CheckoutSessionRequest request, ClaimsPrincipal principal, BillingService billing, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await billing.CheckoutAsync(BillingAccount.User(principal.UserId()), principal.UserId(), request.ParseInterval(), cancellationToken: cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<HostedPageResponse>> PortalAsync(ClaimsPrincipal principal, BillingService billing, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await billing.PortalAsync(BillingAccount.User(principal.UserId()), principal.UserId(), cancellationToken).ConfigureAwait(false)));

    private static async Task<IResult> WebhookAsync(HttpRequest request, IBillingProvider provider, SubscriptionSync sync, CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured)
        {
            return ApiProblems.Create(ErrorCodes.NotFound, "Billing is not enabled on this instance.");
        }

        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (provider.ParseWebhook(payload, request.Headers["Stripe-Signature"].ToString()) is not { } billingEvent)
        {
            return ApiProblems.Create(ErrorCodes.BadRequest, "Invalid signature.");
        }

        await sync.HandleAsync(billingEvent, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }
}
