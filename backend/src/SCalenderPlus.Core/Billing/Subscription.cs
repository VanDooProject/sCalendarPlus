using NodaTime;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Core.Billing;

/// <summary>Who pays: a user (Pro) or an organization (Team).</summary>
public enum BillingSubjectType
{
    User,
    Organization,
}

/// <summary>Sold on top of a paid plan, each as a subscription of its own.</summary>
public enum AddOn
{
    /// <summary>Own name, logo and color on booking pages (docs/product/plans.md "Own branding").</summary>
    Branding,
}

public enum BillingInterval
{
    Month,
    Year,
}

/// <summary>State of a subscription at the payment provider (Stripe's statuses).</summary>
public enum SubscriptionStatus
{
    /// <summary>The first payment has not succeeded (yet).</summary>
    Incomplete,
    Trialing,
    Active,

    /// <summary>A renewal failed and the provider retries (dunning): the plan stays until it gives up.</summary>
    PastDue,

    /// <summary>The retries failed; the subscription still exists.</summary>
    Unpaid,
    Paused,
    Canceled,
}

public static class SubscriptionStatuses
{
    /// <summary>The name in the api and in data exports.</summary>
    public static string Format(SubscriptionStatus status) =>
        status == SubscriptionStatus.PastDue ? "past_due" : status.ToString().ToLowerInvariant();
}

/// <summary>The billing account of a subject at the payment provider (<c>billing_customers</c>); one per subject, kept after a subscription ends.</summary>
public sealed class BillingCustomer
{
    public BillingSubjectType SubjectType { get; set; }

    public Guid SubjectId { get; set; }

    public required string ProviderCustomerId { get; set; }

    public Instant CreatedAt { get; set; }
}

/// <summary>A webhook event that was processed (<c>billing_events</c>): providers deliver events more than once.</summary>
public sealed class ProcessedBillingEvent
{
    /// <summary>The provider's event id.</summary>
    public required string Id { get; set; }

    public required string Type { get; set; }

    public Instant ProcessedAt { get; set; }
}

/// <summary>
/// Local mirror of a subscription (<c>subscriptions</c>). The payment provider is the source of truth: rows are only
/// written by the sync (webhooks, daily reconciliation), and plans are resolved from them without calling the provider.
/// </summary>
public sealed class Subscription
{
    public Guid Id { get; set; }

    public BillingSubjectType SubjectType { get; set; }

    public Guid SubjectId { get; set; }

    public required string ProviderSubscriptionId { get; set; }

    /// <summary>The plan it grants; <see cref="Entitlements.Plan.Free"/> for an add-on, which grants none.</summary>
    public Plan Plan { get; set; }

    /// <summary>Set when it pays for an add-on instead of a plan.</summary>
    public AddOn? AddOn { get; set; }

    public BillingInterval Interval { get; set; }

    /// <summary>Paid quantity (Team seats; 1 for Pro).</summary>
    public int Seats { get; set; }

    public SubscriptionStatus Status { get; set; }

    public Instant StartedAt { get; set; }

    /// <summary>End of the paid period: the next renewal, or the end when <see cref="CancelAt"/> is set.</summary>
    public Instant? CurrentPeriodEnd { get; set; }

    /// <summary>When a cancelled subscription ends; null while it renews.</summary>
    public Instant? CancelAt { get; set; }

    /// <summary>When the subscription stopped granting its plan; null while it does (or if it never did).</summary>
    public Instant? EntitledUntil { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Whether it grants its plan or add-on now.</summary>
    public bool IsEntitled => Grants(Status);

    /// <summary>Whether <paramref name="status"/> grants the plan: paid, or a renewal is being retried.</summary>
    public static bool Grants(SubscriptionStatus status) =>
        status is SubscriptionStatus.Trialing or SubscriptionStatus.Active or SubscriptionStatus.PastDue;
}
