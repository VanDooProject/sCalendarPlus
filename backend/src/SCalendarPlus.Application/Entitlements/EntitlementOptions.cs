using Microsoft.Extensions.Options;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>How plans are resolved (environment variable <c>Billing__Provider</c>).</summary>
public enum BillingProvider
{
    /// <summary>Self-host: every subject has plan <see cref="Plan.SelfHost"/> (unlimited unless <c>Plans__SelfHost__*</c> says otherwise). Default.</summary>
    None,

    /// <summary>
    /// SaaS: plans come from the mirrored Stripe subscriptions. Without one, the reverse trial
    /// (<see cref="PlansOptions.TrialDays"/>) has <see cref="Plan.Pro"/>'s limits, then <see cref="Plan.Free"/> applies.
    /// </summary>
    Stripe,
}

/// <summary>Billing settings (<c>Billing__*</c>).</summary>
public sealed class BillingOptions
{
    public const string SectionName = "Billing";

    public BillingProvider Provider { get; set; } = BillingProvider.None;

    public StripeOptions Stripe { get; set; } = new();
}

/// <summary>The limits of one plan; empty (null) = unlimited. Configured as <c>Plans__{Plan}__{Limit}</c>.</summary>
public sealed class PlanLimitOptions
{
    public int? OwnedCalendars { get; set; }

    public int? OwnedGroups { get; set; }

    public int? MembersPerGroup { get; set; }

    public int? EventsWithOverrides { get; set; }

    public int? OverridesPerEvent { get; set; }

    /// <summary>Limits of web page imports (<c>Plans__{Plan}__Import__*</c>).</summary>
    public ImportLimitOptions Import { get; set; } = new();

    /// <summary>People who can add or change something. Empty for Team, which is charged per seat instead.</summary>
    public int? Editors { get; set; }

    /// <summary>Days of history (<c>GET /audit</c>); older entries are deleted by the retention job.</summary>
    public int? HistoryDays { get; set; }

    public int? ApiTokens { get; set; }

    /// <summary>API tokens may only have read scopes.</summary>
    public bool ReadOnlyApiTokens { get; set; }

    public int? IcsSubscriptions { get; set; }

    public int? Webhooks { get; set; }

    public int? EmbeddedCalendars { get; set; }

    /// <summary>Fields of a booking form besides the name.</summary>
    public int? BookingFormFields { get; set; }

    /// <summary>Fields of a booking form that are asked only after certain answers.</summary>
    public int? BookingFormFlows { get; set; }

    /// <summary>Fields of a booking form that take files.</summary>
    public int? BookingFormFiles { get; set; }

    /// <summary>Booking pages that store appointments only in a remote calendar.</summary>
    public int? RemoteBookingPages { get; set; }

    /// <summary>Shortest interval at which subscribed calendars sync, in minutes (1 to a week).</summary>
    public int MinIcsSyncMinutes { get; set; } = PlanLimitValues.DefaultMinIcsSyncMinutes;

    public PlanLimitValues ToValues() => new(OwnedCalendars, OwnedGroups, MembersPerGroup, EventsWithOverrides, OverridesPerEvent)
    {
        IcsSubscriptions = IcsSubscriptions,
        Webhooks = Webhooks,
        EmbeddedCalendars = EmbeddedCalendars,
        BookingFormFields = BookingFormFields,
        BookingFormFlows = BookingFormFlows,
        BookingFormFiles = BookingFormFiles,
        RemoteBookingPages = RemoteBookingPages,
        MinIcsSyncMinutes = MinIcsSyncMinutes,
        ApiTokens = ApiTokens,
        ReadOnlyApiTokens = ReadOnlyApiTokens,
        HistoryDays = HistoryDays,
        Editors = Editors,
    };
}

/// <summary>Import limits of one plan (docs/product/plans.md); empty (null) = unlimited.</summary>
public sealed class ImportLimitOptions
{
    /// <summary>Import sources in all calendars of the plan's subject.</summary>
    public int? Sources { get; set; }

    /// <summary>Runs per calendar month that use the language model; unchanged pages and structured data are free.</summary>
    public int? LlmRunsPerMonth { get; set; }

    public int? EventsPerRun { get; set; }

    /// <summary>The shortest interval between scheduled runs.</summary>
    public int MinIntervalHours { get; set; } = 1;

    /// <summary>Whether sure entries may be published without approval.</summary>
    public bool AutoPublish { get; set; } = true;
}

/// <summary>A size of the add-on for own branding; empty = unlimited.</summary>
public sealed class BrandingTierOptions
{
    public int? Brands { get; set; }

    public int? PagesPerBrand { get; set; }

    public BrandingLimits ToLimits() => new(Brands, PagesPerBrand);
}

/// <summary>
/// What own branding includes on top of each plan (<c>Plans__Branding__Pro__Brands</c>, …). An admin can give larger
/// sizes by hand (<see cref="Core.Billing.PlanGrant.MaxBrands"/>).
/// </summary>
public sealed class BrandingTiersOptions
{
    public BrandingTierOptions Pro { get; set; } = new() { Brands = 1, PagesPerBrand = 3 };

    public BrandingTierOptions Team { get; set; } = new() { Brands = 5, PagesPerBrand = 3 };
}

/// <summary>
/// Plan limits (<c>Plans__*</c>, e.g. <c>Plans__Free__MembersPerGroup=20</c>, <c>Plans__SelfHost__OwnedGroups=5</c>).
/// The defaults are the numbers of docs/product/plans.md; configuration overrides single values, so marketing
/// can tune limits without a release. Self-host is unlimited by default.
/// </summary>
public sealed class PlansOptions
{
    public const string SectionName = "Plans";

    /// <summary>
    /// Reverse trial (<c>Plans__TrialDays</c>): with a billing provider, every account has <see cref="Plan.Pro"/> for
    /// this many days from its creation, then falls back to <see cref="Plan.Free"/> (over-limit usage stays, only
    /// growth is refused). 0 disables the trial; at most <see cref="MaxTrialDays"/>. Self-host is not affected.
    /// </summary>
    public int TrialDays { get; set; } = 90;

    /// <summary>Upper bound of <see cref="TrialDays"/> (ten years): larger values overflow the trial's end and are surely typos.</summary>
    public const int MaxTrialDays = 3650;

    public PlanLimitOptions Free { get; set; } = new() { OwnedCalendars = 3, OwnedGroups = 1, MembersPerGroup = 15, EventsWithOverrides = 10, OverridesPerEvent = 3, IcsSubscriptions = 1, MinIcsSyncMinutes = 24 * 60, ApiTokens = 1, ReadOnlyApiTokens = true, Webhooks = 0, EmbeddedCalendars = 1, Import = new() { Sources = 1, LlmRunsPerMonth = 8, EventsPerRun = 25, MinIntervalHours = 168, AutoPublish = false }, HistoryDays = 7, Editors = 15, BookingFormFields = 3, BookingFormFlows = 0, BookingFormFiles = 0, RemoteBookingPages = 0 };

    public PlanLimitOptions Pro { get; set; } = new() { OwnedCalendars = 30, OwnedGroups = 10, MembersPerGroup = 150, OverridesPerEvent = 25, IcsSubscriptions = 20, MinIcsSyncMinutes = 60, ApiTokens = 10, Webhooks = 5, Import = new() { Sources = 10, LlmRunsPerMonth = 300, EventsPerRun = 200, MinIntervalHours = 24 }, HistoryDays = 365, Editors = 25 };

    public PlanLimitOptions Team { get; set; } = new() { OwnedCalendars = 300, MembersPerGroup = 1000, OverridesPerEvent = 100, IcsSubscriptions = 100, ApiTokens = 100, Webhooks = 50, Import = new() { Sources = 50, LlmRunsPerMonth = 2000, EventsPerRun = 500 }, HistoryDays = 3 * 365 };

    public PlanLimitOptions SelfHost { get; set; } = new();

    public BrandingTiersOptions Branding { get; set; } = new();

    public PlanLimitOptions For(Plan plan) => plan switch
    {
        Plan.Free => Free,
        Plan.Pro => Pro,
        Plan.Team => Team,
        Plan.SelfHost => SelfHost,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unknown plan."),
    };
}

/// <summary>Fails start-up on negative limits and on trial days outside 0 … 3650 (a typo must not silently lock everyone out or open everything).</summary>
internal sealed class PlansOptionsValidator : IValidateOptions<PlansOptions>
{
    public ValidateOptionsResult Validate(string? name, PlansOptions options)
    {
        var failures = new List<string>();
        if (options.TrialDays is < 0 or > PlansOptions.MaxTrialDays)
        {
            failures.Add($"{PlansOptions.SectionName}:{nameof(PlansOptions.TrialDays)} must be 0 … {PlansOptions.MaxTrialDays} (0 disables the trial).");
        }

        foreach (var (tier, limits) in new[] { (nameof(Plan.Pro), options.Branding.Pro), (nameof(Plan.Team), options.Branding.Team) })
        {
            if (limits.Brands is < 0 || limits.PagesPerBrand is < 0)
            {
                failures.Add($"{PlansOptions.SectionName}:{nameof(PlansOptions.Branding)}:{tier} must be empty (unlimited) or ≥ 0.");
            }
        }

        foreach (var plan in Enum.GetValues<Plan>())
        {
            var limits = options.For(plan).ToValues();
            if (limits.HistoryDays is < 1 or > 36500)
            {
                failures.Add($"{PlansOptions.SectionName}:{plan}:{nameof(PlanLimitOptions.HistoryDays)} must be empty (unlimited) or 1 … 36500.");
            }

            foreach (var limit in PlanLimits.All)
            {
                if (limits.Get(limit) is < 0)
                {
                    failures.Add($"{PlansOptions.SectionName}:{plan}:{limit} must be empty (unlimited) or ≥ 0.");
                }
            }

            if (options.For(plan).Import is { Sources: < 0 } or { LlmRunsPerMonth: < 0 } or { EventsPerRun: < 1 } or { MinIntervalHours: < 1 })
            {
                failures.Add($"{PlansOptions.SectionName}:{plan}:Import needs limits ≥ 0, EventsPerRun and MinIntervalHours ≥ 1.");
            }

            if (limits.MinIcsSyncMinutes is < 1 or > IcsSubscription.MaxIntervalMinutes)
            {
                failures.Add($"{PlansOptions.SectionName}:{plan}:{nameof(PlanLimitOptions.MinIcsSyncMinutes)} must be between 1 and {IcsSubscription.MaxIntervalMinutes}.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
