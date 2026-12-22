using NodaTime;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.WebImport;

namespace SCalendarPlus.Application.WebImport;

/// <summary>What the planner needs to know about an imported event.</summary>
/// <param name="Current">The event's content now; null when it was deleted (it is never imported again).</param>
/// <param name="IsSeries">Someone made it recurring: its times are theirs.</param>
public sealed record KnownItem(ImportItem Item, ImportedEvent? Current, Instant? StartUtc, bool IsSeries);

/// <summary>An event of the calendar near the imported ones, to spot duplicates.</summary>
public sealed record NearbyEvent(Guid Id, string Title, LocalDate Date);

/// <param name="Rejected">Key → what an approver rejected last: the same proposal does not come back.</param>
/// <param name="Complete">The run saw the whole page: missing entries count as missed.</param>
/// <param name="Unusual">The number of entries is far from the usual one: nothing is published without approval.</param>
/// <param name="AutoPublish">The source (and its plan) allow publishing sure entries without approval.</param>
public sealed record PlannerInput(
    IReadOnlyList<NormalizedEntry> Entries,
    IReadOnlyList<KnownItem> Items,
    IReadOnlyDictionary<string, ImportedEvent> Rejected,
    IReadOnlyList<NearbyEvent> Nearby,
    bool Complete,
    bool Unusual,
    bool AutoPublish,
    Instant Now);

/// <summary>A change to propose, or to publish right away (<paramref name="Publish"/>).</summary>
public sealed record PlannedChange(
    string Key,
    ImportAction Action,
    ImportedEvent Proposed,
    ImportedEvent Original,
    ImportFields Fields,
    double Confidence,
    Guid? EventId,
    Guid? DuplicateOfEventId,
    bool Publish);

/// <summary>
/// Compares a page with what was imported before (docs/architecture/llm-import.md §6, §7): pure, no I/O. Updates
/// <see cref="ImportItem.MissedRuns"/> (and the key of entries whose link or id changed) of the given items.
/// </summary>
public static class ImportPlanner
{
    public const double AutoPublishConfidence = 0.85;

    /// <summary>Complete runs in a row without an entry before its cancellation is proposed.</summary>
    public const int MissedRunsBeforeCancel = 2;

    public static IReadOnlyList<PlannedChange> Plan(PlannerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var byKey = input.Items.ToDictionary(i => i.Item.Key, StringComparer.Ordinal);
        var listed = input.Entries.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var unlisted = input.Items.Where(i => !listed.Contains(i.Item.Key)).ToList();
        var importedEvents = input.Items.Select(i => i.Item.EventId).ToHashSet();
        var changes = new List<PlannedChange>();
        foreach (var entry in input.Entries)
        {
            if (!byKey.TryGetValue(entry.Key, out var known) && FindRenamed(entry, unlisted) is { } renamed)
            {
                unlisted.Remove(renamed);
                renamed.Item.Key = entry.Key;
                known = renamed;
            }

            var change = known is null ? Create(entry, input, importedEvents) : Update(entry, known, input);
            if (change is not null && !(input.Rejected.TryGetValue(entry.Key, out var rejected) && rejected.DifferencesTo(entry.Event) is ImportFields.None or ImportFields.Description))
            {
                changes.Add(change);
            }
        }

        if (input.Complete)
        {
            changes.AddRange(PlanMissing(unlisted, input.Rejected, input.Now));
        }

        return changes;
    }

    /// <summary>
    /// Counts one more miss for <paramref name="missing"/> and proposes to cancel those missed often enough. Also
    /// called for unchanged pages, with the items the last run did not find.
    /// </summary>
    public static IReadOnlyList<PlannedChange> PlanMissing(IReadOnlyList<KnownItem> missing, IReadOnlyDictionary<string, ImportedEvent> rejected, Instant now)
    {
        ArgumentNullException.ThrowIfNull(missing);
        ArgumentNullException.ThrowIfNull(rejected);
        var changes = new List<PlannedChange>();
        foreach (var known in missing)
        {
            known.Item.MissedRuns++;
            var cancelled = known.Item.Applied with { Status = EventStatus.Cancelled };
            if (known.Item.MissedRuns >= MissedRunsBeforeCancel
                && known.Current is { Status: not EventStatus.Cancelled } current
                && known.StartUtc > now
                && known.Item.Applied != cancelled
                && rejected.GetValueOrDefault(known.Item.Key) != cancelled)
            {
                // Absence is weak evidence (redesign, pagination): always up to an approver.
                changes.Add(new PlannedChange(known.Item.Key, ImportAction.Cancel, current with { Status = EventStatus.Cancelled }, cancelled, ImportFields.Status, 1, known.Item.EventId, null, Publish: false));
            }
        }

        return changes;
    }

    private static PlannedChange? Create(NormalizedEntry entry, PlannerInput input, HashSet<Guid> importedEvents)
    {
        if (entry.Event.Status == EventStatus.Cancelled)
        {
            return null; // never imported and not taking place
        }

        var date = DateOf(entry.Times);
        var duplicate = input.Nearby
            .Where(n => n.Date == date && !importedEvents.Contains(n.Id))
            .Select(n => (n.Id, Similarity: ImportText.Similarity(n.Title, entry.Event.Title)))
            .Where(n => n.Similarity >= ImportText.DuplicateSimilarity)
            .OrderByDescending(n => n.Similarity)
            .Select(n => (Guid?)n.Id).FirstOrDefault();
        return new PlannedChange(
            entry.Key,
            ImportAction.Create,
            entry.Event,
            entry.Event,
            ImportFields.All,
            entry.Confidence,
            null,
            duplicate,
            MayPublish(entry, input) && duplicate is null);
    }

    private static PlannedChange? Update(NormalizedEntry entry, KnownItem known, PlannerInput input)
    {
        known.Item.MissedRuns = 0;
        if (known.Current is not { } current)
        {
            return null; // deleted here: stays deleted
        }

        // Local edits win: only fields that still have the imported value follow the page.
        var changed = known.Item.Applied.DifferencesTo(entry.Event);
        var edited = known.Item.Applied.DifferencesTo(current) | (known.IsSeries ? ImportFields.Times : ImportFields.None);
        var fields = changed & ~edited & current.DifferencesTo(entry.Event);
        if ((fields & ~ImportFields.Description) == ImportFields.None)
        {
            return null; // a description alone is not worth asking: models word it differently each time
        }

        return new PlannedChange(
            entry.Key,
            ImportAction.Update,
            current.With(fields, entry.Event),
            entry.Event,
            fields,
            entry.Confidence,
            known.Item.EventId,
            null,
            MayPublish(entry, input) && (changed & edited & ~ImportFields.Description) == ImportFields.None);
    }

    private static bool MayPublish(NormalizedEntry entry, PlannerInput input) =>
        input.AutoPublish && !input.Unusual && entry.Confidence >= AutoPublishConfidence;

    /// <summary>An entry whose link or id changed keeps its event: same title and day (and time, if the title is on that day twice).</summary>
    private static KnownItem? FindRenamed(NormalizedEntry entry, List<KnownItem> unlisted)
    {
        var title = ImportText.Normalize(entry.Event.Title);
        return unlisted.FirstOrDefault(i =>
            i.Item.Applied.Start[..10] == entry.Event.Start[..10]
            && (i.Item.Applied.AllDay || entry.Event.AllDay || i.Item.Applied.Start == entry.Event.Start || !HasSameTitleTwice(i, unlisted))
            && ImportText.Normalize(i.Item.Applied.Title) == title);
    }

    private static bool HasSameTitleTwice(KnownItem item, List<KnownItem> items) =>
        items.Any(o => o != item && o.Item.Applied.Start[..10] == item.Item.Applied.Start[..10] && ImportText.Normalize(o.Item.Applied.Title) == ImportText.Normalize(item.Item.Applied.Title));

    internal static LocalDate DateOf(EventTimes times) => times.AllDay ? times.StartDate!.Value : times.StartLocal!.Value.Date;
}
