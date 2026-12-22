using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Application.Billing;

/// <summary>
/// Keeps the seats of a Team subscription at what the organization uses (<see cref="Audience.Seats"/>), in both
/// directions. Once a day is enough, because the provider charges and credits changes by the day; nobody is locked out
/// in between.
/// </summary>
public sealed class SeatSync(IAppDbContext db, IBillingProvider provider, SubscriptionSync sync, AudienceService audience)
{
    /// <returns>Whether the number of seats changed.</returns>
    public async Task<bool> SyncAsync(BillingCustomer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);

        // Not while a payment is overdue: the retried invoice stays as it is.
        var subscriptions = await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectId == customer.SubjectId && s.Plan == Plan.Team && s.AddOn == null && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Trialing))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (subscriptions.Count == 0)
        {
            return false;
        }

        var seats = (await audience.CountAsync(customer.SubjectId, cancellationToken).ConfigureAwait(false)).Seats;
        var changed = false;
        foreach (var subscription in subscriptions.Where(s => s.Seats != seats))
        {
            await provider.SetSeatsAsync(subscription.ProviderSubscriptionId, seats, cancellationToken).ConfigureAwait(false);
            changed = true;
        }

        if (changed)
        {
            await sync.SyncAsync(customer, cancellationToken).ConfigureAwait(false);
        }

        return changed;
    }
}
