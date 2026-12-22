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
            SubscriptionStatuses.Format(subscription.Status),
            subscription.Seats,
            subscription.CurrentPeriodEnd?.ToDateTimeOffset(),
            subscription.CancelAt?.ToDateTimeOffset());
    }
}

/// <param name="Subscription">The current subscription, else the last one that ended; null if there never was one.</param>
/// <param name="CheckoutAvailable">A subscription can be started now.</param>
/// <param name="PortalAvailable">The customer portal can be opened.</param>
/// <param name="Grant">The plan is given by the operator without a subscription; null otherwise. There is no checkout meanwhile.</param>
/// <param name="Branding">The add-on for own branding on booking pages.</param>
public sealed record BillingResponse(SubscriptionResponse? Subscription, bool CheckoutAvailable, bool PortalAvailable, PlanGrantResponse? Grant, AddOnResponse Branding)
{
    public static BillingResponse From(BillingOverview overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return new(
            overview.Subscription is null ? null : SubscriptionResponse.From(overview.Subscription),
            overview.CheckoutAvailable,
            overview.PortalAvailable,
            overview.Grant is null ? null : new(EntitlementErrors.PlanName(overview.Grant.Plan), overview.Grant.EndsAt?.ToDateTimeOffset()),
            AddOnResponse.From(overview.Branding));
    }
}

/// <summary>An add-on: a monthly subscription next to the one of a paid plan.</summary>
/// <param name="Active">Works now: it is paid or given, on top of a paid plan.</param>
/// <param name="ForSale">Can be bought on this instance, with a paid plan.</param>
/// <param name="CheckoutAvailable">Can be bought now.</param>
/// <param name="Status">As in the subscription; null without one.</param>
/// <param name="CurrentPeriodEnd">Next renewal, or the end when <paramref name="CancelAt"/> is set.</param>
/// <param name="CancelAt">When the subscription ends; null while it renews.</param>
/// <param name="Granted">Given by the operator.</param>
/// <param name="GrantEndsAt">When what the operator gave ends; null without a set end.</param>
public sealed record AddOnResponse(
    bool Active, bool ForSale, bool CheckoutAvailable, string? Status, DateTimeOffset? CurrentPeriodEnd, DateTimeOffset? CancelAt, bool Granted, DateTimeOffset? GrantEndsAt)
{
    public static AddOnResponse From(AddOnOverview addOn)
    {
        ArgumentNullException.ThrowIfNull(addOn);
        var subscription = addOn.Subscription is null ? null : SubscriptionResponse.From(addOn.Subscription);
        return new(
            addOn.Active,
            addOn.ForSale,
            addOn.CheckoutAvailable,
            subscription?.Status,
            subscription?.CurrentPeriodEnd,
            subscription?.CancelAt,
            addOn.Grant is not null,
            addOn.Grant?.EndsAt?.ToDateTimeOffset());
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
        billing.MapPost("/branding/checkout-session", CheckoutBrandingAsync).WithName("CreateBrandingCheckoutSession").RequireVerifiedEmail()
            .WithSummary("Subscribe to own branding on the payment provider's checkout page")
            .WithDescription("A monthly add-on to a paid plan. The browser returns to /settings/billing?checkout=branding. 402 feature_not_in_plan without a paid plan (the trial is none); 409 subscription_exists: active already. 503: the provider is unreachable or the add-on is not for sale.");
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

    private static async Task<Ok<HostedPageResponse>> CheckoutBrandingAsync(ClaimsPrincipal principal, BillingService billing, CancellationToken cancellationToken) =>
        TypedResults.Ok(new HostedPageResponse(await billing.CheckoutAddOnAsync(BillingAccount.User(principal.UserId()), principal.UserId(), AddOn.Branding, cancellationToken: cancellationToken).ConfigureAwait(false)));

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
