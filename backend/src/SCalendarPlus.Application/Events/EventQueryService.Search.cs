using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Core.Recurrence;

namespace SCalendarPlus.Application.Events;

/// <summary>Search hits: upcoming ones first (by start), then past ones (latest first); <see cref="Truncated"/> when more are visible to the actor.</summary>
public sealed record EventSearchResult(IReadOnlyList<EventView> Items, bool Truncated);

/// <summary>
/// Full-text search and the category list. Both only consider events the actor may <c>read</c> (permissions.md §8
/// "Derived surfaces"): matching a <c>free_busy</c> event would reveal its title, so such events neither appear
/// nor change <see cref="EventSearchResult.Truncated"/>.
/// </summary>
public sealed partial class EventQueryService
{
    /// <summary>Upper bound of <see cref="CategoriesAsync"/>.</summary>
    public const int MaxCategoryNames = 500;

    private const int SearchBatch = 200;

    /// <summary>How far <see cref="Representative"/> looks for the next occurrence of a series, in growing steps (days).</summary>
    private static readonly int[] _lookAhead = [35, 400, 4000];

    /// <summary>
    /// Events whose title, description or location (or those of a modified occurrence) contain every one of
    /// <paramref name="words"/> as a word prefix, ignoring case and accents. A series appears once: as its next
    /// occurrence (its last one when it is over), or as the matching occurrence when only that one matches.
    /// </summary>
    public async Task<EventSearchResult> SearchAsync(Guid actorId, IReadOnlyList<string> words, int limit, Instant now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(words);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var scope = await ReadScopeAsync(principal, cancellationToken).ConfigureAwait(false);
        string[] terms = [.. words];

        var views = new List<EventView>();
        for (var offset = 0; views.Count <= limit; offset += SearchBatch)
        {
            var rows = await db.Events.FromSql(SearchSql(terms, scope, actorId, now, SearchBatch, offset)).AsNoTracking()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            views.AddRange(await ReadableAsync(principal, scope, rows, cancellationToken).ConfigureAwait(false));
            if (rows.Count < SearchBatch)
            {
                break;
            }
        }

        var truncated = views.Count > limit;
        var page = views.Take(limit).ToList();
        await ShowOccurrencesAsync(page, terms, now, cancellationToken).ConfigureAwait(false);
        var upcoming = page.Where(v => End(v) >= now).OrderBy(Start).ThenBy(v => v.Event.Id);
        var past = page.Where(v => End(v) < now).OrderByDescending(Start).ThenBy(v => v.Event.Id);
        return new EventSearchResult(await WithCreatorNamesAsync([.. upcoming, .. past], cancellationToken).ConfigureAwait(false), truncated);
    }

    /// <summary>The categories of the events the actor may read (one spelling per name, ignoring case), by name.</summary>
    public async Task<IReadOnlyList<string>> CategoriesAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var scope = await ReadScopeAsync(principal, cancellationToken).ConfigureAwait(false);
        var readable = scope.Readable.ToList();

        // Events without overrides in readable calendars need no resolution: they are readable.
        var names = await db.Events.AsNoTracking()
            .Where(e => e.DeletedAt == null && !e.HasOverrides && readable.Contains(e.CalendarId))
            .SelectMany(e => e.Categories)
            .Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var rows = await db.Events.FromSql(ResolvedCategoriesSql(scope, actorId, MaxWindowEvents)).AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        names.AddRange((await ReadableAsync(principal, scope, rows, cancellationToken).ConfigureAwait(false)).SelectMany(v => v.Event.Categories));

        return [.. names.Order(StringComparer.Ordinal).DistinctBy(n => n, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(MaxCategoryNames)];
    }

    /// <summary>
    /// The candidate rows of a search over the GIN indexes on <c>event_search_vector(…)</c> (migration
    /// <c>AddEventSearch</c>). Events of calendars seen only at <c>free_busy</c> are candidates only when something
    /// can raise the actor's level (being the creator, an override); the engine decides.
    /// Public for the EXPLAIN test.
    /// </summary>
    public static FormattableString SearchSql(string[] words, EventReadScope scope, Guid actorId, Instant now, int limit, int offset)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return $"""
            SELECT e.*, e.xmin FROM events AS e
            WHERE e.id IN (
                SELECT m.id FROM events AS m
                WHERE m.deleted_at IS NULL AND event_search_vector(m.title, m.description, m.location) @@ event_search_query({words}::text[])
                UNION
                SELECT x.event_id FROM event_exceptions AS x
                WHERE NOT x.cancelled AND event_search_vector(x.title, x.description, x.location) @@ event_search_query({words}::text[]))
            AND e.deleted_at IS NULL
            AND (e.calendar_id = ANY({scope.Readable}::uuid[])
                OR (e.calendar_id = ANY({scope.BusyOnly}::uuid[]) AND (e.has_overrides OR e.creator_user_id = {actorId}))
                OR (e.has_overrides AND EXISTS (
                    SELECT 1 FROM event_overrides AS o
                    WHERE o.event_id = e.id AND o.level >= 2
                    AND ((o.principal_type = 0 AND o.principal_id = {actorId}) OR (o.principal_type = 1 AND o.principal_id = ANY({scope.GroupIds}::uuid[]))))))
            ORDER BY CASE WHEN upper(e.occurs_range) >= {now} THEN lower(e.occurs_range) END NULLS LAST, lower(e.occurs_range) DESC, e.id
            LIMIT {limit} OFFSET {offset}
            """;
    }

    /// <summary>Events with categories whose level is not simply the calendar's (see <see cref="SearchSql"/>), newest first.</summary>
    private static FormattableString ResolvedCategoriesSql(EventReadScope scope, Guid actorId, int limit) =>
        $"""
        SELECT e.*, e.xmin FROM events AS e
        WHERE e.deleted_at IS NULL AND cardinality(e.categories) > 0
        AND ((e.calendar_id = ANY({scope.Readable}::uuid[]) AND e.has_overrides)
            OR (e.calendar_id = ANY({scope.BusyOnly}::uuid[]) AND (e.has_overrides OR e.creator_user_id = {actorId}))
            OR (e.has_overrides AND EXISTS (
                SELECT 1 FROM event_overrides AS o
                WHERE o.event_id = e.id AND o.level >= 2
                AND ((o.principal_type = 0 AND o.principal_id = {actorId}) OR (o.principal_type = 1 AND o.principal_id = ANY({scope.GroupIds}::uuid[]))))))
        ORDER BY e.id DESC
        LIMIT {limit}
        """;

    private async Task<EventReadScope> ReadScopeAsync(PrincipalContext principal, CancellationToken cancellationToken)
    {
        var visible = await calendars.VisibleAsync(principal, null, cancellationToken).ConfigureAwait(false);
        return new EventReadScope(
            [.. visible.Where(v => v.Level >= CalendarLevel.Read).Select(v => v.Calendar.Id)],
            [.. visible.Where(v => v.Level < CalendarLevel.Read).Select(v => v.Calendar.Id)],
            [.. principal.Groups.Keys],
            visible.ToDictionary(v => v.Calendar.Id, v => (v.Calendar, v.Acl)));
    }

    /// <summary>The rows the actor may read, resolved by the engine, in their order (series as masters, with exceptions).</summary>
    private async Task<IReadOnlyList<EventView>> ReadableAsync(PrincipalContext principal, EventReadScope scope, List<Event> rows, CancellationToken cancellationToken)
    {
        var missing = rows.Select(r => r.CalendarId).Where(id => !scope.Calendars.ContainsKey(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var extra = await db.Calendars.AsNoTracking().Where(c => missing.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var acls = await calendars.AclsAsync(extra, cancellationToken).ConfigureAwait(false);
            foreach (var calendar in extra)
            {
                scope.Calendars[calendar.Id] = (calendar, acls[calendar.Id]);
            }
        }

        var eventOverrides = await OverridesAsync(rows, cancellationToken).ConfigureAwait(false);
        var levels = scope.Calendars.ToDictionary(c => c.Key, c => PermissionEngine.ResolveCalendarLevel(principal, c.Value.Acl));
        var views = rows
            .Where(ev => scope.Calendars.ContainsKey(ev.CalendarId))
            .Select(ev => Resolve(principal, ev, scope.Calendars[ev.CalendarId].Calendar, scope.Calendars[ev.CalendarId].Acl, levels[ev.CalendarId], eventOverrides.GetValueOrDefault(ev.Id)))
            .OfType<EventView>()
            .Where(v => !EventVisibility.IsBusyOnly(v.Level))
            .ToList();
        await LoadExceptionsAsync([.. views.Select(v => v.Event)], cancellationToken).ConfigureAwait(false);
        return views;
    }

    /// <summary>Replaces the series of <paramref name="page"/> by the occurrence to show.</summary>
    private async Task ShowOccurrencesAsync(List<EventView> page, string[] words, Instant now, CancellationToken cancellationToken)
    {
        var seriesIds = page.Where(v => v.Event.IsSeries).Select(v => v.Event.Id).ToArray();
        if (seriesIds.Length == 0)
        {
            return;
        }

        var matchingSeries = (await db.Events.FromSql($"SELECT e.*, e.xmin FROM events AS e WHERE e.id = ANY({seriesIds}) AND event_search_vector(e.title, e.description, e.location) @@ event_search_query({words}::text[])")
            .Select(e => e.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var matchingExceptions = (await db.EventExceptions.FromSql($"SELECT x.* FROM event_exceptions AS x WHERE x.event_id = ANY({seriesIds}) AND NOT x.cancelled AND event_search_vector(x.title, x.description, x.location) @@ event_search_query({words}::text[])")
            .Select(x => new { x.EventId, x.RecurrenceId }).ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(x => x.EventId, x => x.RecurrenceId);

        var budget = new ExpansionBudget(ExpansionBudget.PerWindowQuery);
        for (var i = 0; i < page.Count; i++)
        {
            var series = page[i].Event;
            if (series.IsSeries)
            {
                page[i] = page[i] with
                {
                    Occurrence = matchingSeries.Contains(series.Id)
                        ? Representative(series, now, budget)
                        : Closest(matchingExceptions[series.Id].Select(id => series.FindOccurrence(id)).OfType<EventOccurrence>(), now),
                };
            }
        }
    }

    /// <summary>The next (or running) occurrence of a series, else its last one; null (show the master) when none is found.</summary>
    private static EventOccurrence? Representative(Event series, Instant now, ExpansionBudget budget)
    {
        if (series.SeriesUntilUtc is { } until && until < now)
        {
            return _lookAhead.Select(days => series.Occurrences(until - Duration.FromDays(days), until + Duration.FromSeconds(1), budget: budget).Items)
                .FirstOrDefault(items => items.Count > 0)?[^1];
        }

        return _lookAhead.Select(days => series.Occurrences(now, now + Duration.FromDays(days), budget: budget).Items)
            .FirstOrDefault(items => items.Count > 0)?[0];
    }

    private static EventOccurrence? Closest(IEnumerable<EventOccurrence> occurrences, Instant now)
    {
        var ordered = occurrences.OrderBy(o => o.Times.StartUtc).ToList();
        return ordered.FirstOrDefault(o => o.Times.EndUtc >= now) ?? ordered.LastOrDefault();
    }

    private static Instant End(EventView view) => view.Occurrence?.Times.EndUtc ?? view.Event.EndUtc;
}

/// <summary>
/// Where the actor may find events to read: calendars seen at <c>read</c> or above, calendars seen only at
/// <c>free_busy</c>, and the actor's groups (events shared with them); plus the loaded calendars with their ACLs.
/// </summary>
public sealed record EventReadScope(Guid[] Readable, Guid[] BusyOnly, Guid[] GroupIds, Dictionary<Guid, (Calendar Calendar, CalendarAcl Acl)> Calendars);
