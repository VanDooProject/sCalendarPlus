using NodaTime;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Billing;

/// <summary>
/// The payment provider (Stripe). Every method except <see cref="ParseWebhook"/> calls it over the network and throws
/// <c>503 service_unavailable</c> when it fails or is not configured (<see cref="IsConfigured"/>).
/// </summary>
public interface IBillingProvider
{
    /// <summary>API keys and prices are set. Without them plans still resolve, but nobody can subscribe.</summary>
    bool IsConfigured { get; }

    /// <summary>Subscriptions to <paramref name="plan"/> can be started: configured, with a monthly and a yearly price.</summary>
    bool Sells(Plan plan);

    /// <summary><paramref name="addOn"/> can be subscribed to: configured, with a price.</summary>
    bool Sells(AddOn addOn, Plan plan);

    Task<string> CreateCustomerAsync(NewBillingCustomer customer, CancellationToken cancellationToken = default);

    /// <summary>A hosted checkout page for a new subscription.</summary>
    Task<Uri> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default);

    /// <summary>The hosted page where a customer manages payment methods, invoices, interval and cancellation.</summary>
    Task<Uri> CreatePortalAsync(string customerId, Uri returnUrl, string locale, CancellationToken cancellationToken = default);

    /// <summary>Changes the number of seats from now on; the difference is charged or credited pro rata with the next invoice.</summary>
    Task SetSeatsAsync(string subscriptionId, int seats, CancellationToken cancellationToken = default);

    /// <summary>Lets a subscription end with the period that is paid, instead of renewing.</summary>
    Task CancelAtPeriodEndAsync(string subscriptionId, CancellationToken cancellationToken = default);

    /// <summary>All subscriptions of a customer in their current state, ended ones included.</summary>
    Task<IReadOnlyList<ProviderSubscription>> GetSubscriptionsAsync(string customerId, CancellationToken cancellationToken = default);

    /// <summary>Ends a subscription at once: no renewal, no further payment attempts, no refund.</summary>
    Task CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken = default);

    /// <summary>Verifies the signature of a webhook call and reads which customer it is about; null when the signature is invalid.</summary>
    BillingEvent? ParseWebhook(string payload, string signature);
}

/// <param name="Locale">Language of emails and invoices (<c>en</c>, <c>de</c>).</param>
public sealed record NewBillingCustomer(BillingSubjectType SubjectType, Guid SubjectId, string Email, string Name, string Locale);

/// <param name="AddOn">Subscribe to this add-on, always monthly, instead of <paramref name="Plan"/>.</param>
public sealed record CheckoutRequest(string CustomerId, Plan Plan, BillingInterval Interval, int Seats, Uri SuccessUrl, Uri CancelUrl, string Locale, AddOn? AddOn = null);

/// <param name="Plan">Null when its price is not that of a plan.</param>
/// <param name="AddOn">Null when its price is not that of an add-on.</param>
public sealed record ProviderSubscription(
    string Id,
    Plan? Plan,
    BillingInterval Interval,
    int Seats,
    SubscriptionStatus Status,
    Instant StartedAt,
    Instant? CurrentPeriodEnd,
    Instant? CancelAt,
    Instant? EndedAt,
    AddOn? AddOn = null);

/// <param name="Id">Unique per event: repeated deliveries carry the same id.</param>
/// <param name="CustomerId">The customer the event's object belongs to, if any.</param>
public sealed record BillingEvent(string Id, string Type, string? CustomerId);
