using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Recurrence;

namespace SCalenderPlus.Application.Events;

/// <summary>
/// An event as the viewer sees it: the row (a series master with its exceptions loaded), its calendar (and the
/// engine's ACL of it), the viewer's effective <see cref="Level"/> (never <c>none</c>; below <c>read</c> only the
/// busy projection may be shown), whether it reached them only through an override of a calendar they cannot see
/// (<see cref="SharedWithMe"/>, rule 7), the creator's display name (null for viewers below <c>read</c>, system
/// events and deleted accounts) and, for an occurrence of a series, the <see cref="Occurrence"/> (the level is
/// the series' — exceptions have no ACL of their own — except that transparent occurrences are hidden from
/// <c>free_busy</c> viewers).
/// </summary>
public sealed record EventView(Event Event, Calendar Calendar, CalendarAcl Acl, EventLevel Level, bool SharedWithMe, string? CreatorName, EventOccurrence? Occurrence = null);

/// <summary>A window query: <c>[From, To)</c>, optionally only some calendars, optionally the viewer's zone for all-day events.</summary>
/// <param name="CalendarIds">Only events of these calendars; null = every calendar the viewer sees, plus "Shared with me".</param>
/// <param name="ViewerZone">Places all-day events by their dates in this zone; null = every all-day event that overlaps the window in some zone.</param>
/// <param name="ExpandOccurrences">Series as their occurrences in the window (calendar views) instead of their masters (sync clients).</param>
public sealed record EventWindowQuery(Instant From, Instant To, IReadOnlyCollection<Guid>? CalendarIds = null, DateTimeZone? ViewerZone = null, bool ExpandOccurrences = false);

/// <summary>An event (exceptions loaded) with the levels of several users (<c>none</c> included).</summary>
public sealed record EventAudience(Event Event, IReadOnlyDictionary<Guid, EventLevel> Levels);

/// <summary>The events (or occurrences) of a window, ordered by start; <see cref="Truncated"/> when more than <see cref="EventQueryService.MaxWindowEvents"/> matched.</summary>
public sealed record EventWindow(IReadOnlyList<EventView> Items, bool Truncated);

/// <summary>
/// The permission-aware read side of events — the single choke point of permissions.md §8: every event row is
/// read here and resolved by the pure engine (<see cref="PermissionEngine.ResolveLevel"/>) before anyone sees it;
/// an architecture test forbids <c>IAppDbContext.Events</c> anywhere else except <see cref="EventWriter"/>.
/// Engine inputs come from <see cref="CalendarAccessLoader"/> (principal, calendar ACLs) and
/// <see cref="IEventOverrideSource"/> (overrides, loaded only for events with <c>has_overrides</c>).
/// </summary>
public sealed partial class EventQueryService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    IEventOverrideSource overrides,
    IUserDirectory users)
{
    /// <summary>Result cap of a window query (api.md §4: windows are not paged but bounded): events or occurrences.</summary>
    public const int MaxWindowEvents = 5000;

    /// <summary>Changed events looked at for one digest.</summary>
    public const int MaxChanges = 500;

    /// <summary>
    /// The event as <paramref name="actorId"/> sees it; <c>404</c> for unknown and deleted events and for level
    /// <c>none</c> (incl. transparent events seen at <c>free_busy</c>).
    /// </summary>
    /// <param name="forUpdate">Track the event for changes (use cases check the required level before changing it).</param>
    /// <param name="includeDeleted">Also a deleted event, with the level it had (revisions and restore only).</param>
    public async Task<EventView> GetAsync(Guid actorId, Guid eventId, bool forUpdate = false, bool includeDeleted = false, CancellationToken cancellationToken = default)
    {
        var events = forUpdate ? db.Events.Include(e => e.Exceptions) : db.Events.Include(e => e.Exceptions).AsNoTracking();
        var ev = await events.SingleOrDefaultAsync(e => e.Id == eventId && (includeDeleted || e.DeletedAt == null), cancellationToken).ConfigureAwait(false)
            ?? throw EventErrors.NotFound();
        var calendar = await calendars.FindAclAsync(ev.CalendarId, cancellationToken).ConfigureAwait(false)
            ?? throw EventErrors.NotFound();
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var view = await ResolveAsync(principal, ev, calendar.Calendar, calendar.Acl, cancellationToken).ConfigureAwait(false)
            ?? throw EventErrors.NotFound();
        return (await WithCreatorNamesAsync([view], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// The calendar an event is in, for the locks that writes take before they load and check it
    /// (<see cref="AccessFence"/>); <c>404</c> for unknown and deleted events. No level check: never return it to anyone.
    /// </summary>
    internal async Task<Guid> CalendarOfAsync(Guid eventId, bool includeDeleted, CancellationToken cancellationToken = default) =>
        await db.Events.Where(e => e.Id == eventId && (includeDeleted || e.DeletedAt == null)).Select(e => (Guid?)e.CalendarId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
        ?? throw EventErrors.NotFound();

    /// <inheritdoc cref="CalendarOfAsync(Guid, bool, CancellationToken)"/>
    internal Task<Guid> CalendarOfAsync(Guid eventId, CancellationToken cancellationToken = default) => CalendarOfAsync(eventId, false, cancellationToken);

    /// <summary>The calendars of the events whose overrides name <paramref name="groupId"/> (deleted events included), for the same locks.</summary>
    internal async Task<IReadOnlyList<Guid>> CalendarsWithOverridesForAsync(Guid groupId, CancellationToken cancellationToken = default) =>
        await db.Events
            .Where(e => db.EventOverrides.Any(o => o.EventId == e.Id && o.PrincipalType == PrincipalType.Group && o.PrincipalId == groupId))
            .Select(e => e.CalendarId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The same for the overrides that name <paramref name="userId"/> or one of <paramref name="groupIds"/>.</summary>
    internal async Task<IReadOnlyList<Guid>> CalendarsWithOverridesForAsync(Guid userId, IReadOnlyCollection<Guid> groupIds, CancellationToken cancellationToken = default) =>
        await db.Events
            .Where(e => db.EventOverrides.Any(o => o.EventId == e.Id
                && ((o.PrincipalType == PrincipalType.User && o.PrincipalId == userId)
                    || (o.PrincipalType == PrincipalType.Group && groupIds.Contains(o.PrincipalId!.Value)))))
            .Select(e => e.CalendarId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The event as the user sees it in <paramref name="calendarId"/>, or would see it there had it not been deleted or
    /// moved away (<c>Gone</c>); null for level <c>none</c>. For webhooks, which report such changes.
    /// </summary>
    public async Task<(EventView View, bool Gone)?> FindIncludingGoneAsync(Guid userId, Guid eventId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        var ev = await db.Events.Include(e => e.Exceptions).AsNoTracking().SingleOrDefaultAsync(e => e.Id == eventId, cancellationToken).ConfigureAwait(false);
        if (ev is null || await calendars.FindAclAsync(calendarId, cancellationToken).ConfigureAwait(false) is not { } calendar)
        {
            return null;
        }

        var gone = ev.IsDeleted || ev.CalendarId != calendarId;
        ev.CalendarId = calendarId; // untracked: the engine only resolves an event with the ACL of its own calendar
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        return await ResolveAsync(principal, ev, calendar.Calendar, calendar.Acl, cancellationToken).ConfigureAwait(false) is { } view ? (view, gone) : null;
    }

    /// <summary>The view of an event the actor just created or changed (resolved anew).</summary>
    public async Task<EventView> ViewAsync(Guid actorId, Event ev, Calendar calendar, CalendarAcl acl, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ev);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var view = await ResolveAsync(principal, ev, calendar, acl, cancellationToken).ConfigureAwait(false)
            ?? throw EventErrors.NotFound(); // the actor lost sight of it with this very change
        return (await WithCreatorNamesAsync([view], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>
    /// Events by id for the permission lifecycle (membership and grant removals, group deletion), tracked for update,
    /// deleted ones included (their overrides apply again on restore). No actor and no level check: callers are
    /// system use cases that decide with the engine themselves and never return the rows to anyone.
    /// </summary>
    /// <param name="calendarIds">Only events of these calendars (null: any).</param>
    public async Task<IReadOnlyList<Event>> ForLifecycleAsync(IReadOnlyCollection<Guid> eventIds, IReadOnlyCollection<Guid>? calendarIds = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        if (eventIds.Count == 0)
        {
            return [];
        }

        var ids = eventIds.ToList();
        var events = db.Events.Where(e => ids.Contains(e.Id));
        if (calendarIds is not null)
        {
            var calendarList = calendarIds.ToList();
            events = events.Where(e => calendarList.Contains(e.CalendarId));
        }

        return await events.ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Like <see cref="ForLifecycleAsync"/>, for removing a guest's data: with the exceptions of series.</summary>
    public async Task<IReadOnlyList<Event>> WithExceptionsForLifecycleAsync(IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken = default)
    {
        var ids = eventIds.ToList();
        return ids.Count == 0 ? [] : await db.Events.Include(e => e.Exceptions).Where(e => ids.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The events of <paramref name="eventIds"/> whose details the actor may read (≥ <c>read</c>), untracked, in one
    /// batch; the others are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, Event>> ReadableAsync(Guid actorId, IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        if (eventIds.Count == 0)
        {
            return new Dictionary<Guid, Event>();
        }

        var ids = eventIds.ToList();
        var rows = await db.Events.AsNoTracking().Where(e => ids.Contains(e.Id) && e.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var calendarIds = rows.Select(e => e.CalendarId).Distinct().ToList();
        var acls = await calendars.AclsAsync(await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        return rows
            .Where(e => acls.TryGetValue(e.CalendarId, out var acl) && PermissionEngine.ResolveLevel(principal, acl, e.ToAcl(eventOverrides.GetValueOrDefault(e.Id))) >= EventLevel.Read)
            .ToDictionary(e => e.Id);
    }

    /// <summary>
    /// Id, title and times of the calendar's live single events overlapping the window, for the duplicate check of
    /// imports: a system use case without an actor that must not pass titles on.
    /// </summary>
    internal async Task<IReadOnlyList<Event>> ForDuplicateCheckAsync(Guid calendarId, Instant from, Instant to, CancellationToken cancellationToken) =>
        await db.Events.AsNoTracking()
            .Where(e => e.CalendarId == calendarId && e.DeletedAt == null && e.Rrule == null && e.StartUtc < to && e.EndUtc >= from)
            .OrderBy(e => e.StartUtc).Take(MaxWindowEvents)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Live events by id as <paramref name="principal"/> sees them, for the change feed; events they don't see are
    /// missing. <paramref name="calendarIds"/> limits them to events that are in these calendars now.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, EventView>> ViewsByIdAsync(PrincipalContext principal, IReadOnlyCollection<Guid> eventIds, IReadOnlyCollection<Guid>? calendarIds, CancellationToken cancellationToken = default)
    {
        var ids = eventIds.ToList();
        var query = db.Events.AsNoTracking().Where(e => ids.Contains(e.Id) && e.DeletedAt == null);
        if (calendarIds is not null)
        {
            var only = calendarIds.ToList();
            query = query.Where(e => only.Contains(e.CalendarId));
        }

        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var containers = rows.Select(r => r.CalendarId).Distinct().ToList();
        var calendarRows = await db.Calendars.AsNoTracking().Where(c => containers.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken).ConfigureAwait(false);
        var acls = await calendars.AclsAsync([.. calendarRows.Values], cancellationToken).ConfigureAwait(false);
        var views = rows.Where(r => calendarRows.ContainsKey(r.CalendarId))
            .Select(r => Resolve(principal, r, calendarRows[r.CalendarId], acls[r.CalendarId], PermissionEngine.ResolveCalendarLevel(principal, acls[r.CalendarId]), eventOverrides.GetValueOrDefault(r.Id)))
            .OfType<EventView>().ToList();
        return (await WithCreatorNamesAsync(views, cancellationToken).ConfigureAwait(false)).ToDictionary(v => v.Event.Id);
    }

    /// <summary>
    /// What the change feed needs to decide whether someone could see an event before a change: creator and current
    /// overrides, deleted events included. No level check: never return it to anyone.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, (Guid? CreatorUserId, IReadOnlyList<EventOverride> Overrides)>> AccessByIdAsync(IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken = default)
    {
        var ids = eventIds.ToList();
        var rows = await db.Events.AsNoTracking().Where(e => ids.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Id, r => (r.CreatorUserId, eventOverrides.GetValueOrDefault(r.Id) ?? []));
    }

    /// <summary>
    /// Events outside <paramref name="visibleCalendarIds"/> whose overrides name the principal above <c>none</c>
    /// ("Shared with me"), by id; deleted ones included, so that their deletion can still be told.
    /// </summary>
    internal async Task<IReadOnlyList<Guid>> SharedEventIdsAsync(PrincipalContext principal, IReadOnlyCollection<Guid> visibleCalendarIds, IReadOnlyCollection<Guid>? calendarIds, CancellationToken cancellationToken = default)
    {
        var userId = principal.UserId!.Value;
        var groups = principal.Groups.Keys.ToList();
        var visible = visibleCalendarIds.ToList();
        var events = db.Events.AsNoTracking().Where(e => !visible.Contains(e.CalendarId));
        if (calendarIds is not null)
        {
            var only = calendarIds.ToList();
            events = events.Where(e => only.Contains(e.CalendarId));
        }

        var entries = await db.EventOverrides.AsNoTracking()
            .Where(o => (o.PrincipalType == PrincipalType.User && o.PrincipalId == userId)
                || (o.PrincipalType == PrincipalType.Group && groups.Contains(o.PrincipalId!.Value)))
            .Join(events, o => o.EventId, e => e.Id, (o, _) => o)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // An entry for the user beats those of their groups; a group's entry applies from its minimum role.
        return [.. entries.GroupBy(o => o.EventId)
            .Where(g => (g.FirstOrDefault(o => o.PrincipalType == PrincipalType.User) is { } own
                ? own.Level
                : g.Where(o => principal.Groups[o.PrincipalId!.Value] >= (o.MinRole ?? GroupRole.Viewer)).Select(o => o.Level).DefaultIfEmpty(EventLevel.None).Max()) > EventLevel.None)
            .Select(g => g.Key).Order()];
    }

    /// <summary>
    /// The event and the current level of each of <paramref name="userIds"/>, for messages sent by the worker (no actor);
    /// null when it is deleted. Callers check the recipient's level before they tell them anything about the event.
    /// </summary>
    public async Task<EventAudience?> AudienceAsync(Guid eventId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var ev = await db.Events.Include(e => e.Exceptions).AsNoTracking()
            .SingleOrDefaultAsync(e => e.Id == eventId && e.DeletedAt == null, cancellationToken).ConfigureAwait(false);
        if (ev is null || await calendars.FindAclAsync(ev.CalendarId, cancellationToken).ConfigureAwait(false) is not { } calendar)
        {
            return null;
        }

        var principals = await calendars.PrincipalsAsync(userIds, cancellationToken).ConfigureAwait(false);
        var acl = ev.ToAcl((await OverridesAsync([ev], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(ev.Id));
        return new EventAudience(ev, principals.ToDictionary(p => p.Key, p => PermissionEngine.ResolveLevel(p.Value, calendar.Acl, acl)));
    }

    /// <summary>
    /// What changed in <c>[from, to)</c> among the events <paramref name="userId"/> may read now (level <c>read</c>), by
    /// start: in the calendars they see and have not hidden, and events shared with them. Past events and events the
    /// user added themselves in that time are left out.
    /// </summary>
    public async Task<EventChangeList> ChangesAsync(Guid userId, Instant from, Instant to, Instant now, CancellationToken cancellationToken = default)
    {
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var groupIds = principal.Groups.Keys.ToList();
        var visibleIds = (await calendars.VisibleAsync(principal, cancellationToken: cancellationToken).ConfigureAwait(false)).Select(v => v.Calendar.Id).ToList();
        var rows = await db.Events.AsNoTracking()
            .Where(e => e.UpdatedAt >= from && e.UpdatedAt < to
                && !(e.CreatedAt >= from && (e.CreatorUserId == userId || e.DeletedAt != null))
                && (e.Rrule == null ? e.EndUtc > now : e.SeriesUntilUtc == null || e.SeriesUntilUtc > now)
                && !db.CalendarPrefs.Any(p => p.UserId == userId && p.CalendarId == e.CalendarId && p.Hidden)
                && (visibleIds.Contains(e.CalendarId)
                    || db.EventOverrides.Any(o => o.EventId == e.Id && o.Level > EventLevel.None
                        && ((o.PrincipalType == PrincipalType.User && o.PrincipalId == userId)
                            || (o.PrincipalType == PrincipalType.Group && groupIds.Contains(o.PrincipalId!.Value))))))
            .OrderBy(e => e.StartUtc).ThenBy(e => e.Id)
            .Take(MaxChanges + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var truncated = rows.Count > MaxChanges;
        rows = [.. rows.Take(MaxChanges)];
        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);

        var calendarIds = rows.Select(e => e.CalendarId).Distinct().ToList();
        var byId = await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken).ConfigureAwait(false);
        var acls = await calendars.AclsAsync(byId.Values, cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var changes = rows
            .Where(e => byId.ContainsKey(e.CalendarId)
                && PermissionEngine.ResolveLevel(principal, acls[e.CalendarId], e.ToAcl(eventOverrides.GetValueOrDefault(e.Id))) >= EventLevel.Read)
            .Select(e => new EventChange(
                e.IsDeleted || e.Status == EventStatus.Cancelled ? EventChangeKind.Removed : e.CreatedAt >= from ? EventChangeKind.Added : EventChangeKind.Changed,
                e.Title,
                NextTimes(e, now),
                e.IsSeries,
                byId[e.CalendarId].Name))
            .OrderBy(c => c.Times.StartUtc)
            .ToList();
        return new EventChangeList(changes, truncated);
    }

    /// <summary>The user's level on each of the events; unknown and deleted ones are missing.</summary>
    public async Task<IReadOnlyDictionary<Guid, EventLevel>> LevelsAsync(Guid userId, IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        if (eventIds.Count == 0)
        {
            return new Dictionary<Guid, EventLevel>();
        }

        var events = await db.Events.AsNoTracking().Where(e => eventIds.Contains(e.Id) && e.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var calendarIds = events.Select(e => e.CalendarId).Distinct().ToList();
        var acls = await calendars.AclsAsync(
            await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        var rows = await OverridesAsync(events, cancellationToken).ConfigureAwait(false);
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        return events.Where(e => acls.ContainsKey(e.CalendarId))
            .ToDictionary(e => e.Id, e => PermissionEngine.ResolveLevel(principal, acls[e.CalendarId], e.ToAcl(rows.GetValueOrDefault(e.Id))));
    }

    /// <summary>
    /// Ids of all events of a calendar, deleted ones included, as a part of other queries (the calendar's history).
    /// No level check: callers require calendar level <c>manage</c>, which sees every event.
    /// </summary>
    public IQueryable<Guid> IdsInCalendar(Guid calendarId) => db.Events.Where(e => e.CalendarId == calendarId).Select(e => e.Id);

    /// <summary>
    /// Plan limit <c>events_with_overrides</c> (plans.md): live events with overrides that are still active at
    /// <paramref name="now"/> (<see cref="Core.Entitlements.PlanLimits.IsActive"/> of <see cref="Event.OccursUntil"/>)
    /// in calendars whose plan subject is <paramref name="billingOwnerId"/> — owned by them or by a group they are
    /// the billing owner of.
    /// </summary>
    public Task<int> ActiveEventsWithOverridesAsync(Guid billingOwnerId, Instant now, CancellationToken cancellationToken = default) =>
        ActiveWithOverrides(billingOwnerId, now).CountAsync(cancellationToken);

    /// <summary><see cref="ActiveEventsWithOverridesAsync"/> broken down by the events' creators, most first (null: no creator, e.g. imported).</summary>
    public async Task<IReadOnlyList<(Guid? CreatorId, int Count)>> ActiveEventsWithOverridesByCreatorAsync(Guid billingOwnerId, Instant now, CancellationToken cancellationToken = default)
    {
        var rows = await ActiveWithOverrides(billingOwnerId, now)
            .GroupBy(e => e.CreatorUserId)
            .Select(g => new { CreatorId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderByDescending(r => r.Count).ThenBy(r => r.CreatorId).Select(r => (r.CreatorId, r.Count))];
    }

    /// <summary>The rules of those events, for counting who can edit (<see cref="AudienceService"/>).</summary>
    public async Task<IReadOnlyList<EventAcl>> ActiveOverrideAclsAsync(Guid billingOwnerId, Instant now, CancellationToken cancellationToken = default)
    {
        var rows = await ActiveWithOverrides(billingOwnerId, now).AsNoTracking()
            .Select(e => new { e.Id, e.CalendarId, e.CreatorUserId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byEvent = await overrides.ForEventsAsync([.. rows.Select(e => e.Id)], cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(e => new EventAcl(e.Id, e.CalendarId, e.CreatorUserId, byEvent.GetValueOrDefault(e.Id)))];
    }

    private IQueryable<Event> ActiveWithOverrides(Guid billingOwnerId, Instant now)
    {
        var calendars = db.CalendarsBilledTo(billingOwnerId);
        return db.Events.Where(
            e => e.HasOverrides
                && e.DeletedAt == null
                && ((e.Rrule == null && e.EndUtc > now) || (e.Rrule != null && (e.SeriesUntilUtc == null || e.SeriesUntilUtc > now)))
                && calendars.Any(c => c.Id == e.CalendarId));
    }

    /// <summary>
    /// The users and groups the overrides of the calendar's events name (deleted events included): their
    /// <c>acl_version</c> is bumped when the calendar goes, since its events may sit in their "Shared with me".
    /// </summary>
    public async Task<IReadOnlyList<Principal>> OverridePrincipalsAsync(Guid calendarId, CancellationToken cancellationToken = default)
    {
        var rows = await db.EventOverrides.AsNoTracking()
            .Where(o => (o.PrincipalType == PrincipalType.User || o.PrincipalType == PrincipalType.Group)
                && db.Events.Any(e => e.Id == o.EventId && e.CalendarId == calendarId))
            .Select(o => new { o.PrincipalType, o.PrincipalId })
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => r.PrincipalType == PrincipalType.User ? Principal.User(r.PrincipalId!.Value) : Principal.Group(r.PrincipalId!.Value))];
    }

    /// <summary>
    /// Every event a subscription imported, with exceptions, tracked for update: deleted ones and those moved to other
    /// calendars included. No permission check: for its sync and removal, which never return the rows to anyone.
    /// </summary>
    public async Task<IReadOnlyList<Event>> OfSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken = default) =>
        await db.Events.Include(e => e.Exceptions).Where(e => e.IcsSubscriptionId == subscriptionId).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Live events per subscription (no permission check: callers show them to calendar managers only).</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> SubscriptionEventCountsAsync(IReadOnlyCollection<Guid> subscriptionIds, CancellationToken cancellationToken = default)
    {
        var ids = subscriptionIds.Select(id => (Guid?)id).ToList();
        return await db.Events.Where(e => ids.Contains(e.IcsSubscriptionId) && e.DeletedAt == null)
            .GroupBy(e => e.IcsSubscriptionId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The ids of all live events of a calendar (no permission check: callers resolve them with <see cref="ByIdsAsync"/>).</summary>
    public async Task<IReadOnlyList<Guid>> LiveIdsAsync(Guid calendarId, CancellationToken cancellationToken = default) =>
        await db.Events.Where(e => e.CalendarId == calendarId && e.DeletedAt == null).OrderBy(e => e.Id).Select(e => e.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The live event with this UID (no permission check, like <see cref="LiveIdsAsync"/>).</summary>
    public Task<Guid?> IdByUidAsync(Guid calendarId, string uid, CancellationToken cancellationToken = default) =>
        db.Events.Where(e => e.CalendarId == calendarId && e.Uid == uid && e.DeletedAt == null).Select(e => (Guid?)e.Id)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Whether a live event of <paramref name="calendarId"/> has <paramref name="uid"/> (no permission check: UIDs are per calendar).</summary>
    public Task<bool> UidTakenAsync(Guid calendarId, string uid, CancellationToken cancellationToken = default) =>
        db.Events.AnyAsync(e => e.CalendarId == calendarId && e.Uid == uid && e.DeletedAt == null, cancellationToken);

    /// <summary>Whether the event is live and in <paramref name="calendarId"/> (no permission check: only to keep its resource name).</summary>
    public Task<bool> IsLiveInAsync(Guid eventId, Guid calendarId, CancellationToken cancellationToken = default) =>
        db.Events.AnyAsync(e => e.Id == eventId && e.CalendarId == calendarId && e.DeletedAt == null, cancellationToken);

    /// <summary>
    /// Which of <paramref name="uids"/> live events of <paramref name="calendarId"/> already have (ICS upload dedupe; no
    /// permission check: UIDs are per calendar and only the uploader's own file values come back).
    /// </summary>
    public async Task<IReadOnlySet<string>> ExistingUidsAsync(Guid calendarId, IReadOnlyCollection<string> uids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uids);
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in uids.Distinct(StringComparer.Ordinal).Chunk(1000))
        {
            var found = await db.Events.AsNoTracking()
                .Where(e => e.CalendarId == calendarId && e.DeletedAt == null && chunk.Contains(e.Uid))
                .Select(e => e.Uid)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            existing.UnionWith(found);
        }

        return existing;
    }

    /// <summary>
    /// Events overlapping the window, as the actor sees them (permissions.md §8 listing): (1) the calendars the
    /// actor sees with their ACLs, (2) one SQL query per window over the GiST index <c>(calendar_id, occurs_range)</c>
    /// for those calendars (<see cref="WindowSql"/>), unioned with the events whose overrides name the actor
    /// ("Shared with me"), (3) overrides only for events with <c>has_overrides</c> and exceptions only for series,
    /// (4) untraced resolution in memory — once per series — dropping <c>none</c> and transparent events (or
    /// occurrences) seen at <c>free_busy</c>, (5) series expanded in the window (<see cref="Event.Occurrences"/>):
    /// as occurrences with <see cref="EventWindowQuery.ExpandOccurrences"/>, otherwise as their master when at least
    /// one occurrence overlaps. Beyond <see cref="MaxWindowEvents"/> candidate rows the result is the complete prefix
    /// up to the first row left out (by start) and <see cref="EventWindow.Truncated"/>.
    /// </summary>
    public async Task<EventWindow> WindowAsync(Guid actorId, EventWindowQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, query.CalendarIds, cancellationToken).ConfigureAwait(false);
        var window = await WindowAsync(principal, visible.ToDictionary(v => v.Calendar.Id, v => (v.Calendar, v.Acl)), query, cancellationToken).ConfigureAwait(false);
        return window with { Items = await WithCreatorNamesAsync(window.Items, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>
    /// The window of one calendar for the holder of a share link (<see cref="PrincipalContext.ForShareLink"/>): the
    /// same resolution as for users, the link's level as ceiling; nothing shared from other calendars and no
    /// creator names (<see cref="EventView.CreatorName"/> is null).
    /// </summary>
    public Task<EventWindow> ShareLinkWindowAsync(CalendarLevel linkLevel, Calendar calendar, CalendarAcl acl, EventWindowQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(query);
        return WindowAsync(PrincipalContext.ForShareLink(calendar.Id, linkLevel), new() { [calendar.Id] = (calendar, acl) }, query, cancellationToken);
    }

    private async Task<EventWindow> WindowAsync(
        PrincipalContext principal,
        Dictionary<Guid, (Calendar Calendar, CalendarAcl Acl)> calendarsById,
        EventWindowQuery query,
        CancellationToken cancellationToken)
    {
        var rows = calendarsById.Count == 0
            ? []
            : await db.Events.FromSql(WindowSql([.. calendarsById.Keys], query.From, query.To, MaxWindowEvents + 1)).AsNoTracking()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        (Instant Start, Guid Id)? cutoff = null;
        var truncatedShared = false;
        if (rows.Count > MaxWindowEvents)
        {
            cutoff = (RangeStart(rows[^1]), rows[^1].Id); // rows left out (and their occurrences) start at or after it
            rows.RemoveAt(rows.Count - 1);
        }

        // "Shared with me": events whose overrides name the actor (or one of their groups) above none, also in
        // calendars they cannot see (rule 7) — one query with the window's bounds (index event_overrides(principal_type,
        // principal_id)); events of visible calendars are in the rows already (or left out by the cutoff).
        var groupIds = principal.Groups.Keys.ToList();
        var visibleIds = calendarsById.Keys.ToList();
        var (from, to) = (query.From, query.To);
        var userId = principal.UserId;
        var named = db.Events.AsNoTracking()
            .Where(e => e.DeletedAt == null
                && !visibleIds.Contains(e.CalendarId)
                && (e.StartUtc < to || (e.Rrule != null && e.SeriesStartUtc < to))
                && (e.Rrule == null ? e.EndUtc >= from : e.SeriesUntilUtc == null || e.SeriesUntilUtc >= from)
                && db.EventOverrides.Any(o => o.EventId == e.Id && o.Level > EventLevel.None
                    && ((o.PrincipalType == PrincipalType.User && o.PrincipalId == userId)
                        || (o.PrincipalType == PrincipalType.Group && groupIds.Contains(o.PrincipalId!.Value)))));
        if (query.CalendarIds is { } only)
        {
            var onlyIds = only.ToList();
            named = named.Where(e => onlyIds.Contains(e.CalendarId));
        }

        var sharedRows = userId is null
            ? [] // the holder of a share link: no override of another calendar names them
            : await named.OrderBy(e => e.StartUtc).ThenBy(e => e.Id).Take(MaxWindowEvents + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (sharedRows.Count > 0)
        {
            truncatedShared = sharedRows.Count > MaxWindowEvents;
            rows.AddRange(sharedRows.Take(MaxWindowEvents));
            var missing = sharedRows.Select(r => r.CalendarId).Distinct().ToList();
            var extra = await db.Calendars.AsNoTracking().Where(c => missing.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var extraAcls = await calendars.AclsAsync(extra, cancellationToken).ConfigureAwait(false);
            foreach (var calendar in extra)
            {
                calendarsById[calendar.Id] = (calendar, extraAcls[calendar.Id]);
            }
        }

        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var calendarLevels = calendarsById.ToDictionary(c => c.Key, c => PermissionEngine.ResolveCalendarLevel(principal, c.Value.Acl));
        var views = new List<EventView>(rows.Count);
        var truncated = cutoff is not null || truncatedShared;
        var budget = new ExpansionBudget(ExpansionBudget.PerWindowQuery); // all series of the request together
        foreach (var ev in rows)
        {
            if (!calendarsById.TryGetValue(ev.CalendarId, out var calendar))
            {
                continue;
            }

            var level = PermissionEngine.ResolveLevel(principal, calendar.Acl, ev.ToAcl(eventOverrides.GetValueOrDefault(ev.Id)));
            var shared = calendarLevels[ev.CalendarId] == CalendarLevel.None;
            if (level == EventLevel.None)
            {
                continue;
            }

            if (!ev.IsSeries)
            {
                if (ev.Times.Overlaps(query.From, query.To, query.ViewerZone) && EventVisibility.Effective(level, ev.Transparency) is var effective and not EventLevel.None)
                {
                    views.Add(new EventView(ev, calendar.Calendar, calendar.Acl, effective, shared, null));
                }

                continue;
            }

            // Series: expanded once, resolved once (occurrences share the series' level; transparency may differ).
            var occurrences = ev.Occurrences(query.From, query.To, budget: budget);
            truncated |= occurrences.Truncated;
            var seen = occurrences.Items.Where(o => o.Times.Overlaps(query.From, query.To, query.ViewerZone) && EventVisibility.Effective(level, o.Transparency) != EventLevel.None);
            if (query.ExpandOccurrences)
            {
                views.AddRange(seen.Select(o => new EventView(ev, calendar.Calendar, calendar.Acl, EventVisibility.Effective(level, o.Transparency), shared, null, o)));
            }
            else if (seen.Any() && EventVisibility.Effective(level, ev.Transparency) is var master and not EventLevel.None)
            {
                views.Add(new EventView(ev, calendar.Calendar, calendar.Acl, master, shared, null));
            }
        }

        views.Sort(CompareByStart);
        if (cutoff is { } limit)
        {
            views.RemoveAll(v => (Start(v), v.Event.Id).CompareTo(limit) >= 0);
        }

        if (views.Count > MaxWindowEvents)
        {
            views.RemoveRange(MaxWindowEvents, views.Count - MaxWindowEvents);
            truncated = true;
        }

        return new EventWindow(views, truncated);
    }

    /// <summary>
    /// The times <paramref name="calendarId"/> is taken in <c>[from, to)</c> — busy events and occurrences, cancelled
    /// ones left out — or null when there are more than <see cref="MaxWindowEvents"/>. No actor and no level check:
    /// for booking pages, which must not offer a time that is taken by an event their manager cannot see. Callers
    /// never return the ids or times to anyone.
    /// </summary>
    public async Task<IReadOnlyList<(Guid EventId, EventTimes Times)>?> BusyAsync(Guid calendarId, Instant from, Instant to, DateTimeZone zone, CancellationToken cancellationToken = default)
    {
        var rows = await db.Events.FromSql(WindowSql([calendarId], from, to, MaxWindowEvents + 1)).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count > MaxWindowEvents)
        {
            return null;
        }

        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);
        var busy = new List<(Guid, EventTimes)>(rows.Count);
        var budget = new ExpansionBudget(ExpansionBudget.PerWindowQuery);
        foreach (var ev in rows)
        {
            if (!ev.IsSeries)
            {
                if (IsBusy(ev.Status, ev.Transparency) && ev.Times.Overlaps(from, to, zone))
                {
                    busy.Add((ev.Id, ev.Times));
                }

                continue;
            }

            var occurrences = ev.Occurrences(from, to, budget: budget);
            if (occurrences.Truncated)
            {
                return null;
            }

            busy.AddRange(occurrences.Items.Where(o => IsBusy(o.Status, o.Transparency) && o.Times.Overlaps(from, to, zone)).Select(o => (ev.Id, o.Times)));
        }

        return busy;
    }

    /// <summary>The same for several calendars as <paramref name="actorId"/> sees them: calendars and events hidden from them don't count.</summary>
    public async Task<IReadOnlyList<(Guid EventId, EventTimes Times)>?> BusyAsync(Guid actorId, IReadOnlyCollection<Guid> calendarIds, Instant from, Instant to, DateTimeZone zone, CancellationToken cancellationToken = default)
    {
        var window = await WindowAsync(actorId, new EventWindowQuery(from, to, calendarIds, zone, ExpandOccurrences: true), cancellationToken).ConfigureAwait(false);
        return window.Truncated
            ? null
            : [.. window.Items
                .Where(v => v.Occurrence is { } o ? IsBusy(o.Status, o.Transparency) : IsBusy(v.Event.Status, v.Event.Transparency))
                .Select(v => (v.Event.Id, v.Occurrence?.Times ?? v.Event.Times))];
    }

    private static bool IsBusy(EventStatus status, EventTransparency transparency) =>
        status != EventStatus.Cancelled && transparency == EventTransparency.Opaque;

    /// <summary>
    /// The events of an iCal feed (ical-caldav.md §1.2): series masters (with their exceptions, never expanded) and
    /// single events overlapping <c>[from, ∞)</c> in <paramref name="included"/> — whatever the principal's calendar
    /// level there: the engine decides per event — plus, with <paramref name="sharedWithMe"/>, the events whose
    /// overrides name the user (or one of their groups) in calendars outside <paramref name="notShared"/> ("Shared
    /// with me", rule 7). Resolved once per event (untraced engine); <c>none</c> and transparent events seen at
    /// <c>free_busy</c> are left out. At most <paramref name="limit"/> rows per part, the latest ending first
    /// ("oldest past events dropped first").
    /// </summary>
    /// <param name="notShared">The calendars the user sees (their events are not "shared with me").</param>
    public async Task<IReadOnlyList<EventView>> FeedAsync(
        PrincipalContext principal,
        IReadOnlyList<(Calendar Calendar, CalendarAcl Acl)> included,
        bool sharedWithMe,
        IReadOnlyCollection<Guid> notShared,
        Instant from,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(included);
        ArgumentNullException.ThrowIfNull(notShared);
        var calendarsById = included.ToDictionary(c => c.Calendar.Id, c => (c.Calendar, c.Acl));
        var includedIds = calendarsById.Keys.ToHashSet();
        var rows = calendarsById.Count == 0
            ? []
            : await db.Events.FromSql(FeedSql([.. calendarsById.Keys], from, limit)).AsNoTracking()
                .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (sharedWithMe && principal.UserId is { } userId)
        {
            var groupIds = principal.Groups.Keys.ToList();
            var excluded = notShared.Concat(calendarsById.Keys).Distinct().ToList();
            var shared = await db.Events.AsNoTracking()
                .Where(e => e.DeletedAt == null
                    && !excluded.Contains(e.CalendarId)
                    && (e.Rrule == null ? e.EndUtc >= from : e.SeriesUntilUtc == null || e.SeriesUntilUtc >= from)
                    && db.EventOverrides.Any(o => o.EventId == e.Id && o.Level > EventLevel.None
                        && ((o.PrincipalType == PrincipalType.User && o.PrincipalId == userId)
                            || (o.PrincipalType == PrincipalType.Group && groupIds.Contains(o.PrincipalId!.Value)))))
                .OrderBy(e => e.Rrule != null && e.SeriesUntilUtc == null ? 0 : 1) // infinite series end last
                .ThenByDescending(e => e.Rrule == null ? e.EndUtc : e.SeriesUntilUtc).ThenBy(e => e.Id)
                .Take(limit)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (shared.Count > 0)
            {
                rows.AddRange(shared);
                var missing = shared.Select(r => r.CalendarId).Distinct().Where(id => !calendarsById.ContainsKey(id)).ToList();
                var extra = await db.Calendars.AsNoTracking().Where(c => missing.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
                var extraAcls = await calendars.AclsAsync(extra, cancellationToken).ConfigureAwait(false);
                foreach (var calendar in extra)
                {
                    calendarsById[calendar.Id] = (calendar, extraAcls[calendar.Id]);
                }
            }
        }

        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var views = new List<EventView>(rows.Count);
        foreach (var ev in rows)
        {
            var (calendar, acl) = calendarsById[ev.CalendarId];
            var level = EventVisibility.Effective(PermissionEngine.ResolveLevel(principal, acl, ev.ToAcl(eventOverrides.GetValueOrDefault(ev.Id))), ev.Transparency);
            if (level != EventLevel.None)
            {
                views.Add(new EventView(ev, calendar, acl, level, !includedIds.Contains(ev.CalendarId), null));
            }
        }

        return views;
    }

    /// <summary>Id and creation time of every live event the user created, whether or not they can still see it (personal data export).</summary>
    public async Task<IReadOnlyList<(Guid Id, Instant CreatedAt)>> CreatedByAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var rows = await db.Events.AsNoTracking().Where(e => e.CreatorUserId == userId && e.DeletedAt == null)
            .OrderBy(e => e.Id).Select(e => new { e.Id, e.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(e => (e.Id, e.CreatedAt))];
    }

    /// <summary>
    /// The live events among <paramref name="ids"/> as the principal sees them (CalDAV reports; any calendar), plus the
    /// ids of transparent events they would see if they blocked time: a busy-only viewer loses an event that turns
    /// "free", which sync must report as gone.
    /// </summary>
    public async Task<(IReadOnlyList<EventView> Visible, IReadOnlySet<Guid> HiddenAsFree)> ByIdsAsync(PrincipalContext principal, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(ids);
        var rows = new List<Event>(ids.Count);
        foreach (var chunk in ids.Distinct().Chunk(1000))
        {
            rows.AddRange(await db.Events.AsNoTracking().Where(e => chunk.Contains(e.Id) && e.DeletedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var calendarIds = rows.Select(r => r.CalendarId).Distinct().ToList();
        var byId = await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken).ConfigureAwait(false);
        var acls = await calendars.AclsAsync(byId.Values, cancellationToken).ConfigureAwait(false);
        await LoadExceptionsAsync(rows, cancellationToken).ConfigureAwait(false);
        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var views = new List<EventView>(rows.Count);
        var free = new HashSet<Guid>();
        foreach (var ev in rows.Where(r => byId.ContainsKey(r.CalendarId)))
        {
            var acl = acls[ev.CalendarId];
            var level = PermissionEngine.ResolveLevel(principal, acl, ev.ToAcl(eventOverrides.GetValueOrDefault(ev.Id)));
            if (EventVisibility.Effective(level, ev.Transparency) is var effective and not EventLevel.None)
            {
                views.Add(new EventView(ev, byId[ev.CalendarId], acl, effective, PermissionEngine.ResolveCalendarLevel(principal, acl) == CalendarLevel.None, null));
            }
            else if (level != EventLevel.None)
            {
                free.Add(ev.Id);
            }
        }

        return (views, free);
    }

    /// <summary>
    /// The candidate query of a feed: live events of <paramref name="calendarIds"/> whose <c>occurs_range</c> reaches
    /// <paramref name="from"/> or later (GiST index per calendar, like <see cref="WindowSql"/>), the latest ending
    /// first, at most <paramref name="limit"/>.
    /// </summary>
    public static FormattableString FeedSql(Guid[] calendarIds, Instant from, int limit) =>
        $"""
        SELECT e.* FROM unnest({calendarIds}::uuid[]) AS c(id)
        CROSS JOIN LATERAL (
            SELECT *, xmin FROM events
            WHERE calendar_id = c.id AND deleted_at IS NULL AND occurs_range && tstzrange({from}, 'infinity'::timestamptz, '[)')
        ) AS e
        ORDER BY upper(e.occurs_range) DESC, e.id
        LIMIT {limit}
        """;

    /// <summary>
    /// The candidate query of a window: live events of <paramref name="calendarIds"/> whose <c>occurs_range</c>
    /// overlaps <c>[from, to)</c>, by the start of that range (an earlier moved exception counts for a series), at
    /// most <paramref name="limit"/>. A lateral join per calendar keeps both
    /// columns of the GiST index <c>(calendar_id, occurs_range)</c> usable (GiST cannot search <c>= ANY(array)</c>);
    /// <c>xmin</c> (a system column, not in <c>*</c>) is the row version EF Core materializes.
    /// Public for the EXPLAIN test.
    /// </summary>
    public static FormattableString WindowSql(Guid[] calendarIds, Instant from, Instant to, int limit) =>
        $"""
        SELECT e.* FROM unnest({calendarIds}::uuid[]) AS c(id)
        CROSS JOIN LATERAL (
            SELECT *, xmin FROM events
            WHERE calendar_id = c.id AND deleted_at IS NULL AND occurs_range && tstzrange({from}, {to}, '[)')
        ) AS e
        ORDER BY lower(e.occurs_range), e.id
        LIMIT {limit}
        """;

    /// <summary>The lower bound of <c>occurs_range</c> (the order of <see cref="WindowSql"/>).</summary>
    private static Instant RangeStart(Event ev) =>
        ev.IsSeries && ev.SeriesStartUtc is { } earlier && earlier < ev.StartUtc ? earlier : ev.StartUtc;

    /// <summary>The times of the next occurrence of a series (looked for up to 400 days ahead, the near ones first); otherwise the event's own.</summary>
    private static EventTimes NextTimes(Event ev, Instant now)
    {
        foreach (var days in ev.IsSeries ? (int[])[35, 400] : [])
        {
            if (ev.Occurrences(now, now + Duration.FromDays(days)).Items is [var next, ..])
            {
                return next.Times;
            }
        }

        return ev.Times;
    }

    private static Instant Start(EventView view) => view.Occurrence?.Times.StartUtc ?? view.Event.StartUtc;

    private static int CompareByStart(EventView a, EventView b)
    {
        var byStart = Start(a).CompareTo(Start(b));
        return byStart != 0 ? byStart
            : a.Event.Id != b.Event.Id ? a.Event.Id.CompareTo(b.Event.Id)
            : (a.Occurrence?.RecurrenceId ?? default).CompareTo(b.Occurrence?.RecurrenceId ?? default);
    }

    /// <summary>Attaches the exceptions of the series among <paramref name="rows"/> (one query).</summary>
    private async Task LoadExceptionsAsync(List<Event> rows, CancellationToken cancellationToken)
    {
        var seriesIds = rows.Where(r => r.IsSeries).Select(r => r.Id).ToList();
        if (seriesIds.Count == 0)
        {
            return;
        }

        var exceptions = (await db.EventExceptions.AsNoTracking().Where(x => seriesIds.Contains(x.EventId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(x => x.EventId);
        foreach (var row in rows.Where(r => r.IsSeries))
        {
            row.Exceptions = [.. exceptions[row.Id]];
        }
    }

    private async Task<EventView?> ResolveAsync(PrincipalContext principal, Event ev, Calendar calendar, CalendarAcl acl, CancellationToken cancellationToken)
    {
        var eventOverrides = await OverridesAsync([ev], cancellationToken).ConfigureAwait(false);
        var calendarLevel = PermissionEngine.ResolveCalendarLevel(principal, acl);
        return Resolve(principal, ev, calendar, acl, calendarLevel, eventOverrides.GetValueOrDefault(ev.Id));
    }

    /// <summary>The engine's untraced decision; null for <c>none</c>. <paramref name="calendarLevel"/> only marks "Shared with me".</summary>
    private static EventView? Resolve(
        PrincipalContext principal,
        Event ev,
        Calendar calendar,
        CalendarAcl acl,
        CalendarLevel calendarLevel,
        IReadOnlyList<EventOverride>? eventOverrides)
    {
        var level = EventVisibility.Effective(PermissionEngine.ResolveLevel(principal, acl, ev.ToAcl(eventOverrides)), ev.Transparency);
        if (level == EventLevel.None)
        {
            return null;
        }

        return new EventView(ev, calendar, acl, level, calendarLevel == CalendarLevel.None, null);
    }

    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<EventOverride>>> OverridesAsync(IReadOnlyCollection<Event> events, CancellationToken cancellationToken)
    {
        var withOverrides = events.Where(e => e.HasOverrides).Select(e => e.Id).ToList();
        return withOverrides.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<EventOverride>>()
            : await overrides.ForEventsAsync(withOverrides, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fills <see cref="EventView.CreatorName"/> for views at <c>read</c> or above (one lookup for all creators).</summary>
    private async Task<IReadOnlyList<EventView>> WithCreatorNamesAsync(IReadOnlyList<EventView> views, CancellationToken cancellationToken)
    {
        var creatorIds = views.Where(v => !EventVisibility.IsBusyOnly(v.Level) && v.Event.CreatorUserId is not null)
            .Select(v => v.Event.CreatorUserId!.Value).Distinct().ToList();
        if (creatorIds.Count == 0)
        {
            return views;
        }

        var names = await users.GetAsync(creatorIds, cancellationToken).ConfigureAwait(false);
        return [.. views.Select(v => EventVisibility.IsBusyOnly(v.Level) || v.Event.CreatorUserId is not { } id || !names.TryGetValue(id, out var user)
            ? v
            : v with { CreatorName = user.DisplayName })];
    }
}
