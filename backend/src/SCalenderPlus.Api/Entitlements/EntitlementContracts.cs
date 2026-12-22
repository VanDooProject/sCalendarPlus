using System.Text.Json.Serialization;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Api.Entitlements;

/// <summary>The limits of a plan; <c>null</c> = unlimited.</summary>
/// <param name="OwnedCalendars">Calendars owned by the user or by groups they are the billing owner of.</param>
/// <param name="OwnedGroups">Groups the user is the billing owner of.</param>
/// <param name="MembersPerGroup">Members of one group the user bills.</param>
/// <param name="EventsWithOverrides">Upcoming events with their own permissions, in calendars the user's plan governs.</param>
/// <param name="OverridesPerEvent">Permission entries on one event.</param>
/// <param name="HistoryDays">How many days back the history of calendars, events and groups goes.</param>
/// <param name="Editors">People who can add or change something in any of those calendars; null for Team, which is charged per seat.</param>
/// <param name="IcsSubscriptions">External calendars that calendars the user's plan governs are subscribed to.</param>
/// <param name="MinIcsSyncMinutes">Shortest interval at which subscribed calendars sync, in minutes.</param>
public sealed record PlanLimitsResponse(int? OwnedCalendars, int? OwnedGroups, int? MembersPerGroup, int? EventsWithOverrides, int? OverridesPerEvent, int? IcsSubscriptions, int MinIcsSyncMinutes, int? HistoryDays, int? Editors)
{
    public static PlanLimitsResponse From(PlanLimitValues limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return new(limits.OwnedCalendars, limits.OwnedGroups, limits.MembersPerGroup, limits.EventsWithOverrides, limits.OverridesPerEvent, limits.IcsSubscriptions, limits.MinIcsSyncMinutes, limits.HistoryDays, limits.Editors);
    }
}

/// <summary>What the caller uses of each countable limit; same names as the limits.</summary>
/// <param name="OwnedCalendars">Calendars owned by the user or by groups they are the billing owner of.</param>
/// <param name="OwnedGroups">Groups the user is the billing owner of.</param>
/// <param name="EventsWithOverrides">Upcoming events with their own permissions, in those calendars.</param>
/// <param name="EventsWithOverridesByCreator">The same events by who created them, most first.</param>
/// <param name="MembersPerGroup">Members of each group the user bills, largest first.</param>
/// <param name="Editors">Distinct people who can add or change something in those calendars, through a role, a grant or an upcoming event.</param>
/// <param name="Readers">Everyone else who sees something in them.</param>
/// <param name="Seats">What Team charges for these people.</param>
public sealed record PlanUsageResponse(
    int OwnedCalendars,
    int OwnedGroups,
    int EventsWithOverrides,
    IReadOnlyList<CreatorUsageResponse> EventsWithOverridesByCreator,
    IReadOnlyList<GroupUsageResponse> MembersPerGroup,
    int Editors,
    int Readers,
    int Seats)
{
    public static PlanUsageResponse From(PlanUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return new(
            usage.OwnedCalendars,
            usage.OwnedGroups,
            usage.EventsWithOverrides,
            [.. usage.EventsWithOverridesByCreator.Select(c => new CreatorUsageResponse(c.UserId, c.DisplayName, c.Count))],
            [.. usage.MembersPerGroup.Select(g => new GroupUsageResponse(g.GroupId, g.Name, g.Members))],
            usage.Audience.Editors,
            usage.Audience.Readers,
            usage.Audience.Seats);
    }
}

/// <param name="UserId">Null for events without a creator.</param>
/// <param name="DisplayName">Null when the account no longer exists.</param>
public sealed record CreatorUsageResponse(Guid? UserId, string? DisplayName, int Count);

public sealed record GroupUsageResponse(Guid GroupId, string Name, int Members);

/// <param name="CalendarIds">Calendars to keep active: my own, or of groups I am the billing owner of.</param>
public sealed record ChooseActiveCalendarsRequest([property: JsonRequired] IReadOnlyList<Guid> CalendarIds);

/// <param name="GroupIds">Groups to keep active, all billed to me.</param>
public sealed record ChooseActiveGroupsRequest([property: JsonRequired] IReadOnlyList<Guid> GroupIds);

/// <summary>The caller's plan, its limits and what they use of them.</summary>
/// <param name="Plan"><c>free</c>, <c>pro</c>, <c>team</c> or <c>selfhost</c>.</param>
/// <param name="TrialEndsAt">End of the reverse trial while it runs (plan <c>pro</c>); null otherwise.</param>
public sealed record EntitlementsResponse(string Plan, DateTimeOffset? TrialEndsAt, PlanLimitsResponse Limits, PlanUsageResponse Usage)
{
    public static EntitlementsResponse From(PlanEntitlements entitlements, PlanUsage usage)
    {
        ArgumentNullException.ThrowIfNull(entitlements);
        return new(
            EntitlementErrors.PlanName(entitlements.Plan),
            entitlements.TrialEndsAt?.ToDateTimeOffset(),
            PlanLimitsResponse.From(entitlements.Limits),
            PlanUsageResponse.From(usage));
    }
}
