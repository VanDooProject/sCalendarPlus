using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>
/// Plan limits from configuration (<see cref="PlansOptions"/>). <c>Billing__Provider=none</c> →
/// <see cref="Plan.SelfHost"/>; otherwise the billing owner's subscription (mirrored in <c>subscriptions</c>, never
/// fetched from Stripe here) or a plan given by an admin (<c>plan_grants</c>); without one <see cref="PlanResolution"/>: <see cref="Plan.Pro"/> during the reverse
/// trial of the billing owner's account (for a group's resources: of the older of account and group,
/// <see cref="PlanSubject"/>), <see cref="Plan.Free"/> after it. Organizations have no trial.
/// </summary>
internal sealed class EntitlementService(
    IAppDbContext db,
    IUserDirectory users,
    IClock clock,
    IOptions<BillingOptions> billing,
    IOptions<PlansOptions> plans) : IEntitlementService
{
    public Task<PlanEntitlements> GetAsync(Guid billingOwnerId, CancellationToken cancellationToken = default) =>
        GetAsync(PlanSubject.User(billingOwnerId), cancellationToken);

    public async Task<PlanEntitlements> GetAsync(PlanSubject subject, CancellationToken cancellationToken = default)
    {
        var provider = billing.Value.Provider;
        var options = plans.Value;
        if (provider != BillingProvider.None
            && await PaidPlanAsync(subject.BillingOwnerId, cancellationToken).ConfigureAwait(false) is { } paid)
        {
            return new(paid, options.For(paid).ToValues());
        }

        Instant? anchor = null;
        if (PlanResolution.HasTrial(provider, options))
        {
            var ownerCreatedAt = await users.CreatedAtAsync(subject.BillingOwnerId, cancellationToken).ConfigureAwait(false);
            var groupCreatedAt = subject.GroupId is { } groupId
                ? await db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => (Instant?)g.CreatedAt)
                    .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                : null;
            anchor = PlanResolution.TrialAnchor(ownerCreatedAt, groupCreatedAt);
        }

        return PlanResolution.Resolve(provider, options, anchor, clock.GetCurrentInstant());
    }

    public async Task<BrandingEntitlement> GetBrandingAsync(PlanSubject subject, CancellationToken cancellationToken = default)
    {
        if (billing.Value.Provider == BillingProvider.None)
        {
            return new(OwnBrand: true, PoweredBy: false, new(null, null));
        }

        var id = subject.BillingOwnerId;
        var now = clock.GetCurrentInstant();
        var tiers = plans.Value.Branding;
        var tier = await db.Organizations.AnyAsync(o => o.Id == id, cancellationToken).ConfigureAwait(false) ? tiers.Team : tiers.Pro;
        var grant = await db.PlanGrants.AsNoTracking().ActiveOf(id, now, AddOn.Branding).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var limits = new BrandingLimits(grant?.MaxBrands ?? tier.Brands, grant?.MaxPagesPerBrand ?? tier.PagesPerBrand);
        if (await db.HasPaidPlanAsync(id, now, cancellationToken).ConfigureAwait(false))
        {
            var own = grant is not null || await db.Subscriptions.EntitledOf(id, AddOn.Branding).AnyAsync(cancellationToken).ConfigureAwait(false);
            return new(own, PoweredBy: false, limits);
        }

        return new(OwnBrand: false, PoweredBy: (await GetAsync(subject, cancellationToken).ConfigureAwait(false)).Plan == Plan.Free, limits);
    }

    /// <summary>The highest plan the user or organization pays for (a renewal may be in dunning) or was given by an admin; null without one.</summary>
    private Task<Plan?> PaidPlanAsync(Guid subjectId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking().EntitledOf(subjectId).Select(s => (Plan?)s.Plan)
            .Concat(db.PlanGrants.AsNoTracking().ActiveOf(subjectId, clock.GetCurrentInstant()).Select(g => (Plan?)g.Plan))
            .MaxAsync(cancellationToken);

    public async Task EnsureCanCreateGroupAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (entitlements.Limits.OwnedGroups is null)
        {
            return;
        }

        var owned = await db.Groups.BilledTo(userId).CountAsync(cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.OwnedGroups, entitlements.Limits.OwnedGroups, owned));
    }

    public async Task EnsureCanAddGroupMemberAsync(Guid groupId, Guid billingOwnerId, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(PlanSubject.Group(groupId, billingOwnerId), cancellationToken).ConfigureAwait(false);
        if (entitlements.Limits.MembersPerGroup is null)
        {
            return;
        }

        var members = await db.GroupMembers.CountAsync(m => m.GroupId == groupId, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.MembersPerGroup, entitlements.Limits.MembersPerGroup, members));
    }

    public async Task EnsureCanCreateCalendarAsync(PlanSubject subject, int ownedCalendars, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.OwnedCalendars, entitlements.Limits.OwnedCalendars, ownedCalendars));
    }

    public async Task EnsureCanChangeEventOverridesAsync(PlanSubject subject, OverrideUsage usage, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckOverrideChange(entitlements.Limits, usage));
    }

    public async Task EnsureCanAddIcsSubscriptionAsync(PlanSubject subject, int subscriptions, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.IcsSubscriptions, entitlements.Limits.IcsSubscriptions, subscriptions));
    }

    public async Task EnsureCanAddWebhookAsync(Guid userId, int webhooks, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(userId, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.Webhooks, entitlements.Limits.Webhooks, webhooks));
    }

    public async Task EnsureCanEmbedCalendarAsync(PlanSubject subject, int embeddedCalendars, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckAdd(PlanLimit.EmbeddedCalendars, entitlements.Limits.EmbeddedCalendars, embeddedCalendars));
    }

    public async Task EnsureCanSaveBookingPageAsync(PlanSubject subject, BookingPageUsage usage, CancellationToken cancellationToken = default)
    {
        var entitlements = await GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Throw(entitlements, PlanLimits.CheckBookingPage(entitlements.Limits, usage));
    }

    private static void Throw(PlanEntitlements entitlements, PlanLimitExceeded? exceeded)
    {
        if (exceeded is not null)
        {
            throw EntitlementErrors.LimitReached(entitlements, exceeded);
        }
    }
}

/// <summary>
/// Which plan a billing subject has without a subscription (docs/product/plans.md): self-host without a billing
/// provider; otherwise the reverse trial — <see cref="Plan.Pro"/> for <see cref="PlansOptions.TrialDays"/> days from
/// the account's creation — then <see cref="Plan.Free"/>.
/// </summary>
public static class PlanResolution
{
    /// <summary>Whether plans depend on the account's age (a billing provider and a trial of at least one day).</summary>
    public static bool HasTrial(BillingProvider provider, PlansOptions plans)
    {
        ArgumentNullException.ThrowIfNull(plans);
        return provider != BillingProvider.None && plans.TrialDays > 0;
    }

    /// <summary>The trial's end for an account created at <paramref name="createdAt"/>; null without a trial.</summary>
    public static Instant? TrialEndsAt(BillingProvider provider, PlansOptions plans, Instant? createdAt) =>
        HasTrial(provider, plans) && createdAt is { } created ? created + Duration.FromDays(plans.TrialDays) : null;

    /// <summary>
    /// When the trial of a plan subject starts: the billing owner's account creation, or for a group's resources the
    /// earlier of it and the group's creation — a billing transfer to a new account must not restart the group's
    /// trial. Null (no trial) when the owner's account is unknown.
    /// </summary>
    public static Instant? TrialAnchor(Instant? ownerCreatedAt, Instant? groupCreatedAt) =>
        ownerCreatedAt is { } owner && groupCreatedAt is { } group && group < owner ? group : ownerCreatedAt;

    /// <param name="createdAt">Start of the trial: the billing owner's account creation, for a group's resources <see cref="TrialAnchor"/> (null: unknown, e.g. deleted — no trial).</param>
    public static PlanEntitlements Resolve(BillingProvider provider, PlansOptions plans, Instant? createdAt, Instant now)
    {
        ArgumentNullException.ThrowIfNull(plans);
        if (provider == BillingProvider.None)
        {
            return new(Plan.SelfHost, plans.For(Plan.SelfHost).ToValues());
        }

        return TrialEndsAt(provider, plans, createdAt) is { } ends && now < ends
            ? new(Plan.Pro, plans.For(Plan.Pro).ToValues(), ends)
            : new(Plan.Free, plans.For(Plan.Free).ToValues());
    }
}

/// <summary>
/// The problem of a refused change: <c>402 plan_limit_reached</c> with <c>limit: { key, max, used }</c>, <c>plan</c>
/// and <c>trialEndsAt</c> (always present; null unless the plan is the reverse trial's Pro, so clients can tell it
/// from paid Pro).
/// </summary>
public static class EntitlementErrors
{
    public static AppException LimitReached(PlanEntitlements entitlements, PlanLimitExceeded exceeded)
    {
        ArgumentNullException.ThrowIfNull(entitlements);
        ArgumentNullException.ThrowIfNull(exceeded);
        return new(ErrorCodes.PlanLimitReached, Detail(exceeded), new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["limit"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["key"] = exceeded.Key,
                ["max"] = exceeded.Max,
                ["used"] = exceeded.Used,
            },
            ["plan"] = PlanName(entitlements.Plan),
            ["trialEndsAt"] = entitlements.TrialEndsAt?.ToDateTimeOffset(),
        });
    }

    /// <summary><c>402 feature_not_in_plan</c>: an add-on needs a paid plan, which the trial is not.</summary>
    public static AppException NeedsPaidPlan(AddOn addOn, Plan plan) =>
        new(ErrorCodes.FeatureNotInPlan, $"Subscribe to {plan} first: the add-on extends a paid plan.", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["feature"] = addOn.ToString().ToLowerInvariant(),
            ["plan"] = PlanName(Plan.Free),
            ["trialEndsAt"] = null,
        });

    public static string PlanName(Plan plan) => plan switch
    {
        Plan.Free => "free",
        Plan.Pro => "pro",
        Plan.Team => "team",
        Plan.SelfHost => "selfhost",
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unknown plan."),
    };

    private static string Detail(PlanLimitExceeded exceeded) => exceeded.Limit switch
    {
        PlanLimit.OwnedCalendars => $"Your plan allows {exceeded.Max} calendars.",
        PlanLimit.OwnedGroups => $"Your plan allows {exceeded.Max} own groups.",
        PlanLimit.MembersPerGroup => $"This group's plan allows {exceeded.Max} members.",
        PlanLimit.EmbeddedCalendars => $"Your plan allows {exceeded.Max} calendars on websites.",
        PlanLimit.EventsWithOverrides => $"This calendar's plan allows {exceeded.Max} upcoming events with custom permissions.",
        PlanLimit.ApiTokens => $"Your plan allows {exceeded.Max} API tokens.",
        PlanLimit.Webhooks => $"Your plan allows {exceeded.Max} webhooks.",
        PlanLimit.IcsSubscriptions => $"This calendar's plan allows {exceeded.Max} calendar subscriptions.",
        PlanLimit.Editors => $"The plan allows {exceeded.Max} people who can add or edit events. People who only read don't count.",
        PlanLimit.BookingFormFields => $"This calendar's plan allows {exceeded.Max} fields in a booking form.",
        PlanLimit.BookingFormFlows => $"This calendar's plan allows {exceeded.Max} booking form fields that depend on an answer.",
        PlanLimit.BookingFormFiles => $"This calendar's plan allows {exceeded.Max} booking form fields for files.",
        PlanLimit.RemoteBookingPages => $"This calendar's plan allows {exceeded.Max} booking pages that store appointments only in a remote calendar.",
        _ => $"This calendar's plan allows {exceeded.Max} permission entries per event.",
    };
}
