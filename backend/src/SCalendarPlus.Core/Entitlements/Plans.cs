using NodaTime;

namespace SCalendarPlus.Core.Entitlements;

/// <summary>Plans of docs/product/plans.md. <see cref="SelfHost"/> applies to every subject with <c>Billing__Provider=none</c>.</summary>
public enum Plan
{
    Free,
    Pro,
    Team,
    SelfHost,
}

/// <summary>Countable plan limits (docs/product/plans.md "Limits"); API keys via <see cref="PlanLimits.Key"/>.</summary>
public enum PlanLimit
{
    /// <summary>Calendars whose plan subject is the billing owner (user-owned and owned by groups they bill).</summary>
    OwnedCalendars,

    /// <summary>Groups whose billing owner is the subject.</summary>
    OwnedGroups,

    /// <summary>Members of one group (the group's billing owner's plan).</summary>
    MembersPerGroup,

    /// <summary>Active (not ended) events with at least one permission override, per calendar plan subject.</summary>
    EventsWithOverrides,

    /// <summary>Override entries on one event.</summary>
    OverridesPerEvent,

    /// <summary>Usable personal API tokens of the user.</summary>
    ApiTokens,

    /// <summary>Subscriptions to external calendars, per calendar plan subject.</summary>
    IcsSubscriptions,

    /// <summary>Webhooks of one user.</summary>
    Webhooks,

    /// <summary>Calendars with at least one active website link (<see cref="Calendars.ShareLink.Embed"/>), per calendar plan subject.</summary>
    EmbeddedCalendars,

    /// <summary>Distinct people who can add or change something in any calendar of the subject (<see cref="Audience.Editors"/>).</summary>
    Editors,

    /// <summary>Fields a booking page asks for besides the name; hidden ones do not count.</summary>
    BookingFormFields,

    /// <summary>Fields of a booking page that are asked only after certain answers.</summary>
    BookingFormFlows,

    /// <summary>Fields of a booking page that take files.</summary>
    BookingFormFiles,

    /// <summary>Booking pages that store appointments only in a remote calendar, per calendar plan subject.</summary>
    RemoteBookingPages,
}

/// <summary>The limits of one plan; <c>null</c> = unlimited.</summary>
public sealed record PlanLimitValues(int? OwnedCalendars, int? OwnedGroups, int? MembersPerGroup, int? EventsWithOverrides, int? OverridesPerEvent)
{
    public int? ApiTokens { get; init; }

    /// <summary>API tokens may only have read scopes.</summary>
    public bool ReadOnlyApiTokens { get; init; }

    /// <summary>Shortest default sync interval: keeps the load on external servers reasonable whatever the plan.</summary>
    public const int DefaultMinIcsSyncMinutes = 15;

    public int? IcsSubscriptions { get; init; }

    public int? Webhooks { get; init; }

    public int? EmbeddedCalendars { get; init; }

    public int? BookingFormFields { get; init; }

    public int? BookingFormFlows { get; init; }

    public int? BookingFormFiles { get; init; }

    public int? RemoteBookingPages { get; init; }

    /// <summary>Shortest interval at which subscribed calendars sync, in minutes.</summary>
    public int MinIcsSyncMinutes { get; init; } = DefaultMinIcsSyncMinutes;

    /// <summary>How many days back the history of calendars, events and groups goes (no countable limit, so not in <see cref="PlanLimit"/>).</summary>
    public int? HistoryDays { get; init; }

    /// <summary>People who can edit (<see cref="PlanLimit.Editors"/>); unlimited for Team, which is charged per seat.</summary>
    public int? Editors { get; init; }

    public static PlanLimitValues Unlimited { get; } = new(null, null, null, null, null);

    public int? Get(PlanLimit limit) => limit switch
    {
        PlanLimit.OwnedCalendars => OwnedCalendars,
        PlanLimit.OwnedGroups => OwnedGroups,
        PlanLimit.MembersPerGroup => MembersPerGroup,
        PlanLimit.EventsWithOverrides => EventsWithOverrides,
        PlanLimit.OverridesPerEvent => OverridesPerEvent,
        PlanLimit.ApiTokens => ApiTokens,
        PlanLimit.IcsSubscriptions => IcsSubscriptions,
        PlanLimit.Webhooks => Webhooks,
        PlanLimit.EmbeddedCalendars => EmbeddedCalendars,
        PlanLimit.Editors => Editors,
        PlanLimit.BookingFormFields => BookingFormFields,
        PlanLimit.BookingFormFlows => BookingFormFlows,
        PlanLimit.BookingFormFiles => BookingFormFiles,
        PlanLimit.RemoteBookingPages => RemoteBookingPages,
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "Unknown plan limit."),
    };
}

/// <summary>A refused change: <paramref name="Used"/> of <paramref name="Max"/> are in use (the problem member <c>limit: { key, max, used }</c>).</summary>
public sealed record PlanLimitExceeded(PlanLimit Limit, int Max, int Used)
{
    public string Key => PlanLimits.Key(Limit);
}

/// <summary>
/// How one override change (atomic replace of an event's overrides) affects the plan usage; measured by the
/// override use case in its transaction.
/// </summary>
/// <param name="ActiveEventsWithOverrides">Active events with overrides of the calendar's plan subject, including this event if it already counts.</param>
/// <param name="EventIsActive">The event has not ended (<see cref="PlanLimits.IsActive"/>).</param>
/// <param name="CurrentEntries">Override entries the event has now.</param>
/// <param name="ProposedEntries">Override entries after the change.</param>
/// <param name="OnlyRemovals">Every proposed entry exists already with the same or a higher level (nothing added or raised).</param>
public sealed record OverrideUsage(int ActiveEventsWithOverrides, bool EventIsActive, int CurrentEntries, int ProposedEntries, bool OnlyRemovals);

/// <summary>How saving a booking page affects the plan usage; the counts before are 0 for a new page.</summary>
/// <param name="OtherRemotePages">Other pages of the plan subject that store appointments only in a remote calendar.</param>
public sealed record BookingPageUsage(int FieldsBefore, int Fields, int FlowsBefore, int Flows, bool RemoteBefore, bool Remote, int OtherRemotePages, int FilesBefore = 0, int Files = 0);

/// <summary>Pure plan-limit rules (docs/product/plans.md): what counts, and when a change exceeds a limit.</summary>
public static class PlanLimits
{
    public static IReadOnlyList<PlanLimit> All { get; } =
        [PlanLimit.OwnedCalendars, PlanLimit.OwnedGroups, PlanLimit.MembersPerGroup, PlanLimit.EventsWithOverrides, PlanLimit.OverridesPerEvent, PlanLimit.IcsSubscriptions, PlanLimit.ApiTokens, PlanLimit.Webhooks, PlanLimit.EmbeddedCalendars, PlanLimit.Editors,
            PlanLimit.BookingFormFields, PlanLimit.BookingFormFlows, PlanLimit.BookingFormFiles, PlanLimit.RemoteBookingPages];

    /// <summary>The stable API key of a limit (snake case, e.g. <c>events_with_overrides</c>).</summary>
    public static string Key(PlanLimit limit) => limit switch
    {
        PlanLimit.OwnedCalendars => "owned_calendars",
        PlanLimit.OwnedGroups => "owned_groups",
        PlanLimit.MembersPerGroup => "members_per_group",
        PlanLimit.EventsWithOverrides => "events_with_overrides",
        PlanLimit.OverridesPerEvent => "overrides_per_event",
        PlanLimit.ApiTokens => "api_tokens",
        PlanLimit.IcsSubscriptions => "ics_subscriptions",
        PlanLimit.Webhooks => "webhooks",
        PlanLimit.EmbeddedCalendars => "embedded_calendars",
        PlanLimit.Editors => "editors",
        PlanLimit.BookingFormFields => "booking_form_fields",
        PlanLimit.BookingFormFlows => "booking_form_flows",
        PlanLimit.BookingFormFiles => "booking_form_files",
        PlanLimit.RemoteBookingPages => "remote_booking_pages",
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "Unknown plan limit."),
    };

    /// <summary>
    /// Adding <paramref name="adding"/> to <paramref name="used"/> stays within <paramref name="max"/>
    /// (<c>null</c> = unlimited); null when allowed. Over-limit usage after a downgrade stays — only growth is refused.
    /// </summary>
    public static PlanLimitExceeded? CheckAdd(PlanLimit limit, int? max, int used, int adding = 1) =>
        max is { } m && adding > 0 && used + adding > m ? new PlanLimitExceeded(limit, m, used) : null;

    /// <summary>
    /// An event is active until its last occurrence ended: <paramref name="occursUntil"/> is the upper bound of
    /// <c>occurs_range</c> (end of a single event, <c>series_until_utc</c> of a series; null = infinite series,
    /// always active). Past events do not count against <see cref="PlanLimit.EventsWithOverrides"/>.
    /// </summary>
    public static bool IsActive(Instant? occursUntil, Instant now) => occursUntil is not { } until || until > now;

    /// <summary>What a booking page may gain; what it already has stays after a downgrade and can be saved again.</summary>
    public static PlanLimitExceeded? CheckBookingPage(PlanLimitValues limits, BookingPageUsage usage)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(usage);
        return CheckAdd(PlanLimit.BookingFormFlows, limits.BookingFormFlows, usage.FlowsBefore, usage.Flows - usage.FlowsBefore)
            ?? CheckAdd(PlanLimit.BookingFormFiles, limits.BookingFormFiles, usage.FilesBefore, usage.Files - usage.FilesBefore)
            ?? CheckAdd(PlanLimit.BookingFormFields, limits.BookingFormFields, usage.FieldsBefore, usage.Fields - usage.FieldsBefore)
            ?? CheckAdd(PlanLimit.RemoteBookingPages, limits.RemoteBookingPages, usage.OtherRemotePages, usage.Remote && !usage.RemoteBefore ? 1 : 0);
    }

    /// <summary>
    /// The override limits of plans.md: removing is always allowed (also over the limit after a downgrade);
    /// otherwise the event may carry at most <see cref="PlanLimitValues.OverridesPerEvent"/> entries, and an
    /// active event that gains its first overrides needs room in <see cref="PlanLimitValues.EventsWithOverrides"/>
    /// (an owner already over that limit may add nothing anywhere).
    /// </summary>
    public static PlanLimitExceeded? CheckOverrideChange(PlanLimitValues limits, OverrideUsage usage)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(usage);
        if (usage.OnlyRemovals)
        {
            return null;
        }

        if (limits.OverridesPerEvent is { } perEvent && usage.ProposedEntries > perEvent)
        {
            return new(PlanLimit.OverridesPerEvent, perEvent, usage.CurrentEntries);
        }

        if (!usage.EventIsActive)
        {
            return null;
        }

        // An event that has overrides already counts; one that gains its first ones adds one.
        var after = usage.ActiveEventsWithOverrides + (usage.CurrentEntries > 0 ? 0 : 1);
        return limits.EventsWithOverrides is { } max && after > max
            ? new(PlanLimit.EventsWithOverrides, max, usage.ActiveEventsWithOverrides)
            : null;
    }
}
