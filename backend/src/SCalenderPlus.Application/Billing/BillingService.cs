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
/// <param name="Grant">The plan an admin has given, while it lasts; there is no checkout then.</param>
public sealed record BillingOverview(Subscription? Subscription, bool CheckoutAvailable, bool PortalAvailable, PlanGrant? Grant);

/// <summary>Who a subscription is for: a user (Pro) or an organization (Team).</summary>
/// <param name="ReturnPath">Web app route the hosted pages return to.</param>
public sealed record BillingAccount(BillingSubjectType Type, Guid Id, string ReturnPath)
{
    public static BillingAccount User(Guid userId) => new(BillingSubjectType.User, userId, "/settings/billing");

    public static BillingAccount Organization(Guid organizationId) => new(BillingSubjectType.Organization, organizationId, $"/organizations/{organizationId}");

    /// <summary>The plan that is sold to it.</summary>
    public Plan Plan => PlanOf(Type);

    public static Plan PlanOf(BillingSubjectType type) => type == BillingSubjectType.User ? Plan.Pro : Plan.Team;
}

/// <summary>
/// Billing of a user or an organization: what it subscribes to, and the provider's hosted pages to start (checkout)
/// and manage (portal) it. Callers check that the actor may do so. Nothing here changes a plan; that happens when
/// the provider reports the payment (<see cref="SubscriptionSync"/>).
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
    /// <exception cref="AppException"><c>not_found</c> with <c>Billing__Provider=none</c>.</exception>
    public async Task<BillingOverview> GetAsync(BillingAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        EnsureEnabled();
        var entitled = await EntitledAsync(account.Id, cancellationToken).ConfigureAwait(false);
        var shown = entitled ?? await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectId == account.Id && s.Status != SubscriptionStatus.Incomplete)
            .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var hasCustomer = await db.BillingCustomers.AnyAsync(c => c.SubjectType == account.Type && c.SubjectId == account.Id, cancellationToken).ConfigureAwait(false);
        var grant = await GrantAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new(shown, provider.Sells(account.Plan) && entitled is null && grant is null, provider.IsConfigured && hasCustomer, grant);
    }

    /// <summary>The checkout page for the plan of <paramref name="account"/>.</summary>
    /// <param name="actorId">Who pays: their email address and language go to the provider.</param>
    /// <param name="name">Name on the invoices; null: the actor's.</param>
    /// <exception cref="AppException"><c>subscription_exists</c>, <c>service_unavailable</c>, <c>not_found</c>.</exception>
    public async Task<Uri> CheckoutAsync(BillingAccount account, Guid actorId, BillingInterval interval, int seats = 1, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        EnsureEnabled();
        if (!provider.Sells(account.Plan))
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "Subscriptions are not available yet.");
        }

        if (await GrantAsync(account.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new AppException(ErrorCodes.SubscriptionExists, "The plan is already active without a subscription.");
        }

        var actor = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false))[actorId];
        var customer = await EnsureCustomerAsync(account, actor, name ?? actor.DisplayName, cancellationToken).ConfigureAwait(false);

        // Asks the provider, not only the mirror: paying twice because a webhook is late would be worse than one more call.
        await sync.SyncAsync(customer, cancellationToken).ConfigureAwait(false);
        if (await EntitledAsync(account.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new AppException(ErrorCodes.SubscriptionExists, "There is a subscription already. Change it in the customer portal.");
        }

        return await provider.CreateCheckoutAsync(
            new(customer.ProviderCustomerId, account.Plan, interval, seats, ReturnUrl(account, "?checkout=success"), ReturnUrl(account, "?checkout=cancelled"), actor.Locale),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The customer portal: payment method, invoices, interval, cancellation.</summary>
    /// <exception cref="AppException"><c>not_found</c> before the first checkout, <c>service_unavailable</c>.</exception>
    public async Task<Uri> PortalAsync(BillingAccount account, Guid actorId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        EnsureEnabled();
        if (!provider.IsConfigured)
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "Subscriptions are not available yet.");
        }

        var customer = await db.BillingCustomers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SubjectType == account.Type && c.SubjectId == account.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "There is no billing account yet.");
        var actor = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false))[actorId];
        return await provider.CreatePortalAsync(customer.ProviderCustomerId, ReturnUrl(account, string.Empty), actor.Locale, cancellationToken).ConfigureAwait(false);
    }

    private Task<BillingCustomer> EnsureCustomerAsync(BillingAccount account, UserSummary actor, string name, CancellationToken cancellationToken) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(account.Id, ct).ConfigureAwait(false); // two clicks must not create two customers
            var customer = await db.BillingCustomers
                .SingleOrDefaultAsync(c => c.SubjectType == account.Type && c.SubjectId == account.Id, ct).ConfigureAwait(false);
            if (customer is null)
            {
                var id = await provider.CreateCustomerAsync(new(account.Type, account.Id, actor.Email, name, actor.Locale), ct).ConfigureAwait(false);
                customer = new BillingCustomer { SubjectType = account.Type, SubjectId = account.Id, ProviderCustomerId = id, CreatedAt = clock.Now() };
                db.BillingCustomers.Add(customer);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return customer;
        }, cancellationToken);

    private Task<Subscription?> EntitledAsync(Guid subjectId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking().EntitledOf(subjectId)
            .OrderByDescending(s => s.Plan).ThenByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken);

    private Task<PlanGrant?> GrantAsync(Guid subjectId, CancellationToken cancellationToken) =>
        db.PlanGrants.AsNoTracking().ActiveOf(subjectId, clock.GetCurrentInstant()).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    private Uri ReturnUrl(BillingAccount account, string query) => new(app.Value.PublicBaseUrl.TrimEnd('/') + account.ReturnPath + query);

    private void EnsureEnabled()
    {
        if (billing.Value.Provider == BillingProvider.None)
        {
            throw new AppException(ErrorCodes.NotFound, "Billing is not enabled on this instance.");
        }
    }
}
