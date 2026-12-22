using SCalendarPlus.Application.Import;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Application.Subscriptions;

/// <summary>An imported event whose values differ from the external calendar's.</summary>
public sealed record IcsSyncUpdate(Event Existing, Event Incoming);

/// <summary>What a sync changes.</summary>
/// <param name="Create">Events that are new in the external calendar.</param>
/// <param name="Update">Imported events that changed there.</param>
/// <param name="Cancel">Imported events cancelled there.</param>
/// <param name="Missing">Imported events that have not ended and are no longer there.</param>
/// <param name="Returned">Imported events that were missing in an earlier run and are there again.</param>
public sealed record IcsSyncPlan(
    IReadOnlyList<Event> Create,
    IReadOnlyList<IcsSyncUpdate> Update,
    IReadOnlyList<Event> Cancel,
    IReadOnlyList<Event> Missing,
    IReadOnlyList<Event> Returned);

/// <summary>
/// Compares the external calendar with the events imported from it (ical-caldav.md §2). Pure: no database. Events
/// match by UID. Those edited, moved or deleted here are left alone, as are events that already ended and vanished
/// there; UIDs the calendar has from elsewhere are not imported.
/// </summary>
public static class IcsSyncPlanner
{
    /// <param name="incoming">The external calendar, as the one-time upload would import it.</param>
    /// <param name="imported">Every event of the subscription, deleted ones and those moved to other calendars included.</param>
    /// <param name="takenUids">UIDs of the calendar's live events, whatever their origin.</param>
    public static IcsSyncPlan Plan(IcsImportPlan incoming, IReadOnlyCollection<Event> imported, IReadOnlySet<string> takenUids, NodaTime.Instant now)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(imported);
        ArgumentNullException.ThrowIfNull(takenUids);
        var byUid = imported.ToDictionary(e => e.Uid, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var create = new List<Event>();
        var update = new List<IcsSyncUpdate>();
        var cancel = new List<Event>();
        foreach (var item in incoming.Items)
        {
            seen.Add(item.Uid); // also events that cannot be read (any more): they are still there
            var existing = byUid.GetValueOrDefault(item.Uid);
            if (item.Action == IcsImportAction.Create)
            {
                if (existing is null)
                {
                    if (!takenUids.Contains(item.Uid))
                    {
                        create.Add(item.Event!);
                    }
                }
                else if (Follows(existing) && !SameValues(existing, item.Event!))
                {
                    update.Add(new IcsSyncUpdate(existing, item.Event!));
                }
            }
            else if (item is { Action: IcsImportAction.Skip, Reason: IcsImportCodes.Cancelled }
                && existing is { Status: not EventStatus.Cancelled } && Follows(existing))
            {
                cancel.Add(existing);
            }
        }

        var following = imported.Where(Follows).ToList();
        return new IcsSyncPlan(
            create,
            update,
            cancel,
            [.. following.Where(e => !seen.Contains(e.Uid) && e.Status != EventStatus.Cancelled && (e.OccursUntil is not { } until || until > now))],
            [.. following.Where(e => seen.Contains(e.Uid) && e.MissedSyncs > 0)]);
    }

    /// <summary>Whether the event still follows the external calendar.</summary>
    public static bool Follows(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        return ev is { DeletedAt: null, LocallyModifiedAt: null };
    }

    /// <summary>Equal in everything an import sets.</summary>
    private static bool SameValues(Event a, Event b) =>
        a.Title == b.Title
        && a.Description == b.Description
        && a.Location == b.Location
        && a.Url == b.Url
        && a.Status == b.Status
        && a.Transparency == b.Transparency
        && a.Categories.SequenceEqual(b.Categories, StringComparer.Ordinal)
        && SameSchedule(a, b)
        && SameExceptions(a, b);

    /// <summary>Equal times and recurrence.</summary>
    public static bool SameSchedule(Event a, Event b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.AllDay == b.AllDay
            && a.StartLocal == b.StartLocal
            && a.EndLocal == b.EndLocal
            && a.StartDate == b.StartDate
            && a.EndDate == b.EndDate
            && a.TimeZone == b.TimeZone
            && a.StartUtc == b.StartUtc
            && a.EndUtc == b.EndUtc
            && a.Rrule == b.Rrule
            && a.RDates.SequenceEqual(b.RDates)
            && a.ExDates.SequenceEqual(b.ExDates);
    }

    /// <summary>Equal modified and cancelled occurrences.</summary>
    public static bool SameExceptions(Event a, Event b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Exceptions.Count == b.Exceptions.Count && a.Exceptions.Select(Values).ToHashSet().SetEquals(b.Exceptions.Select(Values));
    }

    private static object Values(EventExceptionEntry x) => (
        x.RecurrenceId,
        x.Cancelled,
        (x.Title, x.Description, x.Location, x.Status, x.Transparency),
        (x.StartLocal, x.EndLocal, x.StartDate, x.EndDate, x.StartUtc, x.EndUtc));
}
