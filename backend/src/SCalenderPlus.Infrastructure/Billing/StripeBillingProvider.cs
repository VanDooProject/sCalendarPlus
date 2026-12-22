using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Entitlements;
using Stripe;
using Stripe.Checkout;
using Plan = SCalenderPlus.Core.Entitlements.Plan;
using Subscription = Stripe.Subscription;
using SubscriptionStatus = SCalenderPlus.Core.Billing.SubscriptionStatus;

namespace SCalenderPlus.Infrastructure.Billing;

/// <summary><see cref="IBillingProvider"/> on Stripe Billing: hosted Checkout and Customer Portal, Stripe Tax, signed webhooks.</summary>
internal sealed partial class StripeBillingProvider(
    IHttpClientFactory httpClients,
    IOptions<BillingOptions> options,
    ILogger<StripeBillingProvider> logger) : IBillingProvider
{
    public const string HttpClientName = "stripe";

    private const int MaxNetworkRetries = 1;

    private StripeOptions Settings => options.Value.Stripe;

    public bool IsConfigured => options.Value.Provider == BillingProvider.Stripe && Settings.IsConfigured;

    public bool Sells(Plan plan) =>
        IsConfigured && Settings.Prices.For(plan, BillingInterval.Month) is not null && Settings.Prices.For(plan, BillingInterval.Year) is not null;

    public bool Sells(AddOn addOn, Plan plan) => IsConfigured && Settings.Prices.For(addOn, plan) is not null;

    public Task<string> CreateCustomerAsync(NewBillingCustomer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return CallAsync(async client =>
        {
            var created = await new CustomerService(client).CreateAsync(
                new CustomerCreateOptions
                {
                    Email = customer.Email,
                    Name = customer.Name,
                    PreferredLocales = [customer.Locale],
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["scal_subject"] = $"{customer.SubjectType.ToString().ToLowerInvariant()}:{customer.SubjectId}",
                    },
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return created.Id;
        });
    }

    public Task<Uri> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var price = (request.AddOn is { } addOn ? Settings.Prices.For(addOn, request.Plan) : Settings.Prices.For(request.Plan, request.Interval))
            ?? throw new AppException(ErrorCodes.ServiceUnavailable, "This is not for sale yet.");
        return CallAsync(async client =>
        {
            var session = await new SessionService(client).CreateAsync(
                new SessionCreateOptions
                {
                    Mode = "subscription",
                    Customer = request.CustomerId,
                    LineItems = [new SessionLineItemOptions { Price = price, Quantity = request.Seats }],
                    SuccessUrl = request.SuccessUrl.AbsoluteUri,
                    CancelUrl = request.CancelUrl.AbsoluteUri,
                    Locale = request.Locale,
                    AutomaticTax = new SessionAutomaticTaxOptions { Enabled = Settings.AutomaticTax },
                    BillingAddressCollection = "required",
                    TaxIdCollection = new SessionTaxIdCollectionOptions { Enabled = true },
                    CustomerUpdate = new SessionCustomerUpdateOptions { Address = "auto", Name = "auto" }, // tax follows the address given here
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new Uri(session.Url);
        });
    }

    public Task<Uri> CreatePortalAsync(string customerId, Uri returnUrl, string locale, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(returnUrl);
        return CallAsync(async client =>
        {
            var session = await new Stripe.BillingPortal.SessionService(client).CreateAsync(
                new Stripe.BillingPortal.SessionCreateOptions { Customer = customerId, ReturnUrl = returnUrl.AbsoluteUri, Locale = locale },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return new Uri(session.Url);
        });
    }

    public Task SetSeatsAsync(string subscriptionId, int seats, CancellationToken cancellationToken = default) =>
        CallAsync(async client =>
        {
            var service = new SubscriptionService(client);
            var subscription = await service.GetAsync(subscriptionId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await service.UpdateAsync(
                subscriptionId,
                new SubscriptionUpdateOptions
                {
                    Items = [new SubscriptionItemOptions { Id = subscription.Items.Data[0].Id, Quantity = seats }],
                    ProrationBehavior = "create_prorations",
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        });

    public Task CancelAtPeriodEndAsync(string subscriptionId, CancellationToken cancellationToken = default) =>
        CallAsync(client => new SubscriptionService(client).UpdateAsync(
            subscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = true }, cancellationToken: cancellationToken));

    public Task<IReadOnlyList<ProviderSubscription>> GetSubscriptionsAsync(string customerId, CancellationToken cancellationToken = default) =>
        CallAsync<IReadOnlyList<ProviderSubscription>>(async client =>
        {
            var result = new List<ProviderSubscription>();
            var all = new SubscriptionService(client).ListAutoPagingAsync(
                new SubscriptionListOptions { Customer = customerId, Status = "all", Limit = 100 },
                cancellationToken: cancellationToken);
            await foreach (var subscription in all.ConfigureAwait(false))
            {
                result.Add(Map(subscription));
            }

            return result;
        });

    public Task CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default) =>
        CallAsync(client => new SubscriptionService(client).CancelAsync(subscriptionId, cancellationToken: cancellationToken));

    public BillingEvent? ParseWebhook(string payload, string signature)
    {
        try
        {
            EventUtility.ValidateSignature(payload, signature, Settings.WebhookSecret);
        }
        catch (StripeException ex)
        {
            LogInvalidSignature(logger, ex);
            return null;
        }

        // Read by hand: Stripe.net only parses events of its own API version, and nothing but these three fields is used.
        using var json = JsonDocument.Parse(payload);
        var root = json.RootElement;
        var type = root.GetProperty("type").GetString()!;
        var subject = root.GetProperty("data").GetProperty("object");
        var customer = type.StartsWith("customer.", StringComparison.Ordinal) && subject.GetProperty("object").GetString() == "customer"
            ? subject.GetProperty("id").GetString()
            : subject.TryGetProperty("customer", out var reference)
                ? reference.ValueKind switch
                {
                    JsonValueKind.String => reference.GetString(),
                    JsonValueKind.Object => reference.GetProperty("id").GetString(),
                    _ => null,
                }
                : null;
        return new(root.GetProperty("id").GetString()!, type, customer);
    }

    private ProviderSubscription Map(Subscription subscription)
    {
        // Checkout creates exactly one item; the portal swaps its price.
        var item = subscription.Items.Data[0];
        var periodEnd = ToInstant(item.CurrentPeriodEnd);
        return new(
            subscription.Id,
            Settings.Prices.PlanOf(item.Price.Id),
            item.Price.Recurring?.Interval == "year" ? BillingInterval.Year : BillingInterval.Month,
            (int)item.Quantity,
            MapStatus(subscription.Status),
            ToInstant(subscription.StartDate),
            periodEnd,
            subscription.CancelAt is { } cancelAt ? ToInstant(cancelAt) : subscription.CancelAtPeriodEnd ? periodEnd : null,
            subscription.EndedAt is { } endedAt ? ToInstant(endedAt) : null,
            Settings.Prices.AddOnOf(item.Price.Id));
    }

    /// <summary>An unknown (future) status grants nothing.</summary>
    private static SubscriptionStatus MapStatus(string status) => status switch
    {
        "trialing" => SubscriptionStatus.Trialing,
        "active" => SubscriptionStatus.Active,
        "past_due" => SubscriptionStatus.PastDue,
        "unpaid" => SubscriptionStatus.Unpaid,
        "canceled" or "incomplete_expired" => SubscriptionStatus.Canceled,
        "paused" => SubscriptionStatus.Paused,
        _ => SubscriptionStatus.Incomplete,
    };

    private static Instant ToInstant(DateTime value) => Instant.FromDateTimeUtc(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private async Task<T> CallAsync<T>(Func<IStripeClient, Task<T>> call)
    {
        if (!IsConfigured)
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "Subscriptions are not available yet.");
        }

        var http = new SystemNetHttpClient(httpClients.CreateClient(HttpClientName), MaxNetworkRetries, enableTelemetry: false);
        try
        {
            return await call(new StripeClient(new StripeClientOptions { ApiKey = Settings.SecretKey, HttpClient = http })).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StripeException or HttpRequestException)
        {
            LogCallFailed(logger, ex);
            throw new AppException(ErrorCodes.ServiceUnavailable, "The payment provider cannot be reached right now. Try again in a few minutes.");
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Stripe call failed")]
    private static partial void LogCallFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe webhook with an invalid signature")]
    private static partial void LogInvalidSignature(ILogger logger, Exception exception);
}
