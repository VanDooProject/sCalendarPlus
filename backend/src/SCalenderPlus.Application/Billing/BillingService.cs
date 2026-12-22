using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Application.Billing;

/// <param name="Subscription">The subscription that grants the plan, or the most recent ended one; null if there never was one.</param>
/// <param name="CheckoutAvailable">A new subscription can be started now.</param>
/// <param name="PortalAvailable">The customer portal can be opened (there is a customer).</param>
public sealed record BillingOverview(Subscription? Subscription, bool CheckoutAvailable, bool PortalAvailable);

/// <summary>
/// A user's own billing: what they subscribe to, and the provider's hosted pages to start (checkout) and manage
/// (portal) it. Nothing here changes a plan; that happens when the provider reports the payment
/// (<see cref="SubscriptionSync"/>).
/// </summary>
public sealed class BillingService(
    IAppDbContext db,
    IBillingProvider provider,
    SubscriptionSync sync,
    IUserDirectory users,
    IOptions<BillingOptions> billing,
    IOptions<AppOptions> app,
    IClock clock)
{
    /// <summary>Web app route the hosted pages return to.</summary>
    public const string ReturnPath = "/settings/billing";

    /// <exception cref="AppException"><c>not_found</c> with <c>Billing__Provider=none</c>.</exception>
    public async Task<BillingOverview> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        var entitled = await EntitledAsync(userId, cancellationToken).ConfigureAwait(false);
        var shown = entitled ?? await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectType == BillingSubjectType.User && s.SubjectId == userId && s.Status != SubscriptionStatus.Incomplete)
            .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var hasCustomer = await db.BillingCustomers.AnyAsync(c => c.SubjectType == BillingSubjectType.User && c.SubjectId == userId, cancellationToken).ConfigureAwait(false);
        return new(shown, provider.IsConfigured && entitled is null, provider.IsConfigured && hasCustomer);
    }

    /// <summary>The checkout page for Pro.</summary>
    /// <exception cref="AppException"><c>subscription_exists</c>, <c>service_unavailable</c>, <c>not_found</c>.</exception>
    public async Task<Uri> CheckoutAsync(Guid userId, BillingInterval interval, CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        EnsureConfigured();
        var user = (await users.GetAsync([userId], cancellationToken).ConfigureAwait(false))[userId];
        var customer = await EnsureCustomerAsync(user, cancellationToken).ConfigureAwait(false);

        // Asks the provider, not only the mirror: paying twice because a webhook is late would be worse than one more call.
        await sync.SyncAsync(customer, cancellationToken).ConfigureAwait(false);
        if (await EntitledAsync(userId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new AppException(ErrorCodes.SubscriptionExists, "You already have a subscription. Change it in the customer portal.");
        }

        return await provider.CreateCheckoutAsync(
            new(customer.ProviderCustomerId, Plan.Pro, interval, 1, ReturnUrl("?checkout=success"), ReturnUrl("?checkout=cancelled"), user.Locale),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The customer portal: payment method, invoices, interval, cancellation.</summary>
    /// <exception cref="AppException"><c>not_found</c> before the first checkout, <c>service_unavailable</c>.</exception>
    public async Task<Uri> PortalAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        EnsureEnabled();
        EnsureConfigured();
        var customer = await db.BillingCustomers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SubjectType == BillingSubjectType.User && c.SubjectId == userId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "There is no billing account yet.");
        var user = (await users.GetAsync([userId], cancellationToken).ConfigureAwait(false))[userId];
        return await provider.CreatePortalAsync(customer.ProviderCustomerId, ReturnUrl(string.Empty), user.Locale, cancellationToken).ConfigureAwait(false);
    }

    private Task<BillingCustomer> EnsureCustomerAsync(UserSummary user, CancellationToken cancellationToken) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(user.Id, ct).ConfigureAwait(false); // two clicks must not create two customers
            var customer = await db.BillingCustomers
                .SingleOrDefaultAsync(c => c.SubjectType == BillingSubjectType.User && c.SubjectId == user.Id, ct).ConfigureAwait(false);
            if (customer is null)
            {
                var id = await provider.CreateCustomerAsync(new(BillingSubjectType.User, user.Id, user.Email, user.DisplayName, user.Locale), ct).ConfigureAwait(false);
                customer = new BillingCustomer { SubjectType = BillingSubjectType.User, SubjectId = user.Id, ProviderCustomerId = id, CreatedAt = clock.Now() };
                db.BillingCustomers.Add(customer);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return customer;
        }, cancellationToken);

    private Task<Subscription?> EntitledAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking().EntitledOf(BillingSubjectType.User, userId)
            .OrderByDescending(s => s.Plan).ThenByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken);

    private Uri ReturnUrl(string query) => new(app.Value.PublicBaseUrl.TrimEnd('/') + ReturnPath + query);

    private void EnsureEnabled()
    {
        if (billing.Value.Provider == BillingProvider.None)
        {
            throw new AppException(ErrorCodes.NotFound, "Billing is not enabled on this instance.");
        }
    }

    private void EnsureConfigured()
    {
        if (!provider.IsConfigured)
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "Subscriptions are not available yet.");
        }
    }
}
