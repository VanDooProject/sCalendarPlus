using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Application.Billing;

/// <summary>
/// Stripe account settings (<c>Billing__Stripe__*</c>). All empty: plans and limits apply, but nobody can subscribe
/// (the web app hides checkout). A partly configured account fails start-up.
/// </summary>
public sealed class StripeOptions
{
    /// <summary>Secret or restricted API key (<c>sk_…</c>, <c>rk_…</c>).</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>Signing secret of the webhook endpoint (<c>whsec_…</c>).</summary>
    public string WebhookSecret { get; set; } = string.Empty;

    /// <summary>Let Stripe Tax compute VAT; needs a tax registration in the Stripe account.</summary>
    public bool AutomaticTax { get; set; } = true;

    public StripePriceOptions Prices { get; set; } = new();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>Stripe price ids (<c>price_…</c>) per plan and interval.</summary>
public sealed class StripePriceOptions
{
    public string ProMonthly { get; set; } = string.Empty;

    public string ProYearly { get; set; } = string.Empty;

    public string TeamMonthly { get; set; } = string.Empty;

    public string TeamYearly { get; set; } = string.Empty;

    /// <summary>The price to sell; null when the plan is not for sale.</summary>
    public string? For(Plan plan, BillingInterval interval)
    {
        var id = (plan, interval) switch
        {
            (Plan.Pro, BillingInterval.Month) => ProMonthly,
            (Plan.Pro, BillingInterval.Year) => ProYearly,
            (Plan.Team, BillingInterval.Month) => TeamMonthly,
            (Plan.Team, BillingInterval.Year) => TeamYearly,
            _ => null,
        };
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }

    /// <summary>The plan a price belongs to; null for prices that are not configured (e.g. retired ones).</summary>
    public Plan? PlanOf(string priceId) =>
        string.IsNullOrWhiteSpace(priceId) ? null
        : priceId == ProMonthly || priceId == ProYearly ? Plan.Pro
        : priceId == TeamMonthly || priceId == TeamYearly ? Plan.Team
        : null;
}

/// <summary>Refuses a half-configured Stripe account: without the webhook secret, payments would never change a plan.</summary>
internal sealed class BillingOptionsValidator : IValidateOptions<BillingOptions>
{
    public ValidateOptionsResult Validate(string? name, BillingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Provider != BillingProvider.Stripe || !options.Stripe.IsConfigured)
        {
            return ValidateOptionsResult.Success;
        }

        var prefix = $"{BillingOptions.SectionName}:{nameof(BillingOptions.Stripe)}";
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Stripe.WebhookSecret))
        {
            failures.Add($"{prefix}:WebhookSecret is required with a SecretKey.");
        }

        if (options.Stripe.Prices.For(Plan.Pro, BillingInterval.Month) is null || options.Stripe.Prices.For(Plan.Pro, BillingInterval.Year) is null)
        {
            failures.Add($"{prefix}:Prices:ProMonthly and ProYearly are required with a SecretKey.");
        }

        if (options.Stripe.Prices.For(Plan.Team, BillingInterval.Month) is null != options.Stripe.Prices.For(Plan.Team, BillingInterval.Year) is null)
        {
            failures.Add($"{prefix}:Prices:TeamMonthly and TeamYearly belong together: set both to sell Team, or none.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
