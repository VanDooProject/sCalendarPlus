using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Billing;

internal static class SubscriptionQueries
{
    /// <summary>
    /// The subject's subscriptions that grant their plan now (<see cref="Subscription.Grants"/>), or with
    /// <paramref name="addOn"/> those that grant this add-on.
    /// </summary>
    public static IQueryable<Subscription> EntitledOf(this IQueryable<Subscription> subscriptions, Guid subjectId, AddOn? addOn = null) =>
        subscriptions.Where(s => s.SubjectId == subjectId && s.AddOn == addOn
            && (s.Status == SubscriptionStatus.Trialing || s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue));
}

/// <summary>
/// Mirrors subscriptions of the payment provider into <c>subscriptions</c>. Events only say <em>which</em> customer
/// changed: the current state is always read from the provider, so late, repeated and reordered events cannot bring
/// back an old state. Syncs of one subject are serialized (advisory lock on the subject id).
/// </summary>
public sealed partial class SubscriptionSync(IAppDbContext db, IBillingProvider provider, PlanEnforcementService enforcement, IAuditLog audit, IClock clock, ILogger<SubscriptionSync> logger)
{
    public const string AuditResourceType = "subscription";
    public const string AuditChanged = "subscription.changed";

    /// <summary>How long processed event ids are kept (Stripe retries for up to three days).</summary>
    public static readonly Duration EventRetention = Duration.FromDays(30);

    /// <summary>Processes a verified webhook event once; events about unknown customers are ignored.</summary>
    /// <returns>Whether the event was processed now (false: a duplicate, or nothing to do).</returns>
    public async Task<bool> HandleAsync(BillingEvent billingEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(billingEvent);
        if (billingEvent.CustomerId is not { } customerId || await FindCustomerAsync(customerId, cancellationToken).ConfigureAwait(false) is not { } customer)
        {
            LogIgnored(logger, billingEvent.Id, billingEvent.Type);
            return false;
        }

        var processed = await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(customer.SubjectId, ct).ConfigureAwait(false);
            if (await db.BillingEvents.AnyAsync(e => e.Id == billingEvent.Id, ct).ConfigureAwait(false))
            {
                return false;
            }

            db.BillingEvents.Add(new ProcessedBillingEvent { Id = billingEvent.Id, Type = billingEvent.Type, ProcessedAt = clock.Now() });
            await SyncLockedAsync(customer, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        await EnforcePlanAsync(customer, cancellationToken).ConfigureAwait(false);
        return processed;
    }

    /// <summary>Brings the subject's mirrored subscriptions up to date.</summary>
    public async Task SyncAsync(BillingCustomer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(customer.SubjectId, ct).ConfigureAwait(false);
            await SyncLockedAsync(customer, ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        await EnforcePlanAsync(customer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends every subscription of the subject at the provider, also those of unknown prices, and mirrors the result.
    /// Repeatable: ended ones are left alone.
    /// </summary>
    public async Task CancelAllAsync(BillingCustomer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        var current = await provider.GetSubscriptionsAsync(customer.ProviderCustomerId, cancellationToken).ConfigureAwait(false);
        foreach (var running in current.Where(s => s.Status != SubscriptionStatus.Canceled))
        {
            await provider.CancelSubscriptionAsync(running.Id, cancellationToken).ConfigureAwait(false);
        }

        await SyncAsync(customer, cancellationToken).ConfigureAwait(false);
    }

    private async Task SyncLockedAsync(BillingCustomer customer, CancellationToken cancellationToken)
    {
        var current = await provider.GetSubscriptionsAsync(customer.ProviderCustomerId, cancellationToken).ConfigureAwait(false);
        var mirrored = await db.Subscriptions
            .Where(s => s.SubjectType == customer.SubjectType && s.SubjectId == customer.SubjectId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = clock.Now();

        foreach (var remote in current)
        {
            var local = mirrored.SingleOrDefault(s => s.ProviderSubscriptionId == remote.Id);
            var addOn = remote.Plan is null ? remote.AddOn ?? local?.AddOn : null;
            if ((addOn is null ? remote.Plan ?? local?.Plan : Plan.Free) is not { } plan)
            {
                LogUnknownPrice(logger, remote.Id);
                continue;
            }

            if (local is null)
            {
                local = new Subscription
                {
                    Id = Guid.CreateVersion7(),
                    SubjectType = customer.SubjectType,
                    SubjectId = customer.SubjectId,
                    ProviderSubscriptionId = remote.Id,
                    Status = SubscriptionStatus.Incomplete,
                };
                db.Subscriptions.Add(local);
                Apply(local, remote, plan, addOn, before: null, now);
            }
            else
            {
                Apply(local, remote, plan, addOn, State(local), now);
            }
        }

        // The provider forgets nothing it billed; a missing one was test data or belongs to another account now.
        foreach (var gone in mirrored.Where(s => s.Status != SubscriptionStatus.Canceled && current.All(r => r.Id != s.ProviderSubscriptionId)))
        {
            var before = State(gone);
            SetStatus(gone, SubscriptionStatus.Canceled, now);
            Record(gone, before, now);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// After the commit, because it locks rows before the subject. A repeated event does it again, in case it failed
    /// the first time.
    /// </summary>
    private async Task EnforcePlanAsync(BillingCustomer customer, CancellationToken cancellationToken)
    {
        await enforcement.EnforceAsync(customer.SubjectId, cancellationToken).ConfigureAwait(false);
        await EndUnusableAddOnsAsync(customer.SubjectId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Add-ons work only on top of a paid plan: once that is gone, they do not renew, so nobody goes on paying for
    /// something they cannot use. The daily reconciliation covers a plan given by an admin that ends by itself.
    /// </summary>
    private async Task EndUnusableAddOnsAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var renewing = await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectId == subjectId && s.AddOn != null && s.CancelAt == null
                && (s.Status == SubscriptionStatus.Trialing || s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue))
            .Select(s => s.ProviderSubscriptionId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (renewing.Count == 0 || await db.HasPaidPlanAsync(subjectId, clock.GetCurrentInstant(), cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        foreach (var id in renewing)
        {
            await provider.CancelAtPeriodEndAsync(id, cancellationToken).ConfigureAwait(false);
            LogAddOnEnds(logger, id);
        }
    }

    private void Apply(Subscription local, ProviderSubscription remote, Plan plan, AddOn? addOn, SubscriptionState? before, Instant now)
    {
        local.Plan = plan;
        local.AddOn = addOn;
        local.Interval = remote.Interval;
        local.Seats = remote.Seats;
        local.StartedAt = remote.StartedAt;
        local.CurrentPeriodEnd = remote.CurrentPeriodEnd;
        local.CancelAt = remote.CancelAt;
        SetStatus(local, remote.Status, remote.EndedAt ?? now);
        Record(local, before, now);
    }

    private static void SetStatus(Subscription subscription, SubscriptionStatus status, Instant endedAt)
    {
        var wasEntitled = subscription.IsEntitled;
        subscription.Status = status;
        if (subscription.IsEntitled)
        {
            subscription.EntitledUntil = null;
        }
        else if (wasEntitled)
        {
            subscription.EntitledUntil = endedAt;
        }
    }

    private void Record(Subscription subscription, SubscriptionState? before, Instant now)
    {
        var after = State(subscription);
        if (after == before)
        {
            return;
        }

        subscription.UpdatedAt = now;
        audit.Record(AuditChanged, AuditResourceType, subscription.Id.ToString(), before, after, subscription.SubjectId);
    }

    private Task<BillingCustomer?> FindCustomerAsync(string providerCustomerId, CancellationToken cancellationToken) =>
        db.BillingCustomers.AsNoTracking().SingleOrDefaultAsync(c => c.ProviderCustomerId == providerCustomerId, cancellationToken);

    private static SubscriptionState State(Subscription s) =>
        new(EntitlementErrors.PlanName(s.Plan), s.Interval.ToString(), s.Seats, s.Status.ToString(), s.CurrentPeriodEnd?.ToDateTimeOffset(), s.CancelAt?.ToDateTimeOffset(), s.AddOn?.ToString().ToLowerInvariant());

    private sealed record SubscriptionState(string Plan, string Interval, int Seats, string Status, DateTimeOffset? CurrentPeriodEnd, DateTimeOffset? CancelAt, string? AddOn);

    [LoggerMessage(Level = LogLevel.Information, Message = "Billing event {EventId} ({EventType}) is about no known customer; ignored")]
    private static partial void LogIgnored(ILogger logger, string eventId, string eventType);

    [LoggerMessage(Level = LogLevel.Information, Message = "The paid plan ended, so add-on subscription {SubscriptionId} ends with its period")]
    private static partial void LogAddOnEnds(ILogger logger, string subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Subscription {SubscriptionId} has a price that is not in Billing:Stripe:Prices; it grants no plan")]
    private static partial void LogUnknownPrice(ILogger logger, string subscriptionId);
}
