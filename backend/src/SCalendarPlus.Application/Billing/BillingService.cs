using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Billing;

/// <param name="Subscription">The subscription that grants the plan, or the most recent ended one; null if there never was one.</param>
/// <param name="CheckoutAvailable">A new subscription can be started now.</param>
/// <param name="PortalAvailable">The customer portal can be opened (there is a customer).</param>
/// <param name="Grant">The plan an admin has given, while it lasts; there is no checkout then.</param>
/// <param name="Branding">The add-on for own branding.</param>
public sealed record BillingOverview(Subscription? Subscription, bool CheckoutAvailable, bool PortalAvailable, PlanGrant? Grant, AddOnOverview Branding);

/// <param name="Active">It is paid or given, and there is the paid plan it needs.</param>
/// <param name="ForSale">It has a price on this instance.</param>
/// <param name="Subscription">The subscription that pays for it now.</param>
/// <param name="Grant">Given by an admin, while it lasts.</param>
/// <param name="CheckoutAvailable">It can be subscribed to now.</param>
public sealed record AddOnOverview(bool Active, bool ForSale, Subscription? Subscription, PlanGrant? Grant, bool CheckoutAvailable);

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
            .Where(s => s.SubjectId == account.Id && s.AddOn == null && s.Status != SubscriptionStatus.Incomplete)
            .OrderByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var hasCustomer = await db.BillingCustomers.AnyAsync(c => c.SubjectType == account.Type && c.SubjectId == account.Id, cancellationToken).ConfigureAwait(false);
        var grant = await GrantAsync(account.Id, cancellationToken).ConfigureAwait(false);
        return new(
            shown,
            provider.Sells(account.Plan) && entitled is null && grant is null,
            provider.IsConfigured && hasCustomer,
            grant,
            await AddOnAsync(account, AddOn.Branding, hasPlan: entitled is not null || grant is not null, cancellationToken).ConfigureAwait(false));
    }

    private async Task<AddOnOverview> AddOnAsync(BillingAccount account, AddOn addOn, bool hasPlan, CancellationToken cancellationToken)
    {
        var subscription = await EntitledAsync(account.Id, cancellationToken, addOn).ConfigureAwait(false);
        var grant = await GrantAsync(account.Id, cancellationToken, addOn).ConfigureAwait(false);
        var has = subscription is not null || grant is not null;
        var forSale = provider.Sells(addOn, account.Plan);
        return new(has && hasPlan, forSale, subscription, grant, forSale && hasPlan && !has);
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

    /// <summary>The checkout page for an add-on: a monthly subscription next to the plan's, whatever interval that has.</summary>
    /// <exception cref="AppException"><c>feature_not_in_plan</c> without a paid plan, <c>subscription_exists</c>, <c>service_unavailable</c>, <c>not_found</c>.</exception>
    public async Task<Uri> CheckoutAddOnAsync(BillingAccount account, Guid actorId, AddOn addOn, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        EnsureEnabled();
        if (!provider.Sells(addOn, account.Plan))
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "This add-on is not available yet.");
        }

        var actor = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false))[actorId];
        var customer = await EnsureCustomerAsync(account, actor, name ?? actor.DisplayName, cancellationToken).ConfigureAwait(false);
        await sync.SyncAsync(customer, cancellationToken).ConfigureAwait(false); // as for plans: never charge twice
        var hasPlan = await db.HasPaidPlanAsync(account.Id, clock.GetCurrentInstant(), cancellationToken).ConfigureAwait(false);
        if (!hasPlan)
        {
            throw EntitlementErrors.NeedsPaidPlan(addOn, account.Plan);
        }

        var current = await AddOnAsync(account, addOn, hasPlan, cancellationToken).ConfigureAwait(false);
        if (!current.CheckoutAvailable)
        {
            throw new AppException(ErrorCodes.SubscriptionExists, "The add-on is already active.");
        }

        return await provider.CreateCheckoutAsync(
            new(customer.ProviderCustomerId, account.Plan, BillingInterval.Month, Seats: 1, ReturnUrl(account, "?checkout=branding"), ReturnUrl(account, "?checkout=cancelled"), actor.Locale, addOn),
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

    private Task<Subscription?> EntitledAsync(Guid subjectId, CancellationToken cancellationToken, AddOn? addOn = null) =>
        db.Subscriptions.AsNoTracking().EntitledOf(subjectId, addOn)
            .OrderByDescending(s => s.Plan).ThenByDescending(s => s.StartedAt).FirstOrDefaultAsync(cancellationToken);

    private Task<PlanGrant?> GrantAsync(Guid subjectId, CancellationToken cancellationToken, AddOn? addOn = null) =>
        db.PlanGrants.AsNoTracking().ActiveOf(subjectId, clock.GetCurrentInstant(), addOn).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    private Uri ReturnUrl(BillingAccount account, string query) => new(app.Value.PublicBaseUrl.TrimEnd('/') + account.ReturnPath + query);

    private void EnsureEnabled()
    {
        if (billing.Value.Provider == BillingProvider.None)
        {
            throw new AppException(ErrorCodes.NotFound, "Billing is not enabled on this instance.");
        }
    }
}
