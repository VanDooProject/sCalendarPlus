using System.Text.Json;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Events;

/// <summary>
/// The write side of the event choke point (permissions.md §8): the only place besides
/// <see cref="EventQueryService"/> that touches <c>IAppDbContext.Events</c> and <c>EventExceptions</c>
/// (architecture test). It adds new rows (events, exceptions of a series), removes exceptions and appends the
/// sync log (<c>calendar_changes</c>) for every change; changes of loaded events are tracked by the context (the
/// query service loads them, with their exceptions, for update). Permission checks happen before, in the use cases.
/// Exception changes are logged as an <c>upsert</c> of their series (sync clients fetch the series resource).
/// Staged only: the caller's <c>SaveChangesAsync</c> commits rows, log and audit together.
/// </summary>
public sealed class EventWriter(IAppDbContext db, IJobScheduler jobs, IClock clock)
{
    /// <summary>Stages a new event and its <c>upsert</c> log row.</summary>
    public void Add(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        db.Events.Add(ev);
        Log(ev.CalendarId, ev.Id, CalendarChangeKind.Upsert);
    }

    /// <summary>
    /// Logs a change of a (tracked) event by a user: <c>upsert</c>, or <c>delete</c> once it is soft-deleted. An
    /// imported event stops following its subscription.
    /// </summary>
    public void Changed(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        MarkLocallyModified(ev);
        Synced(ev);
    }

    /// <summary>Like <see cref="Changed"/>, for changes by the sync of the event's subscription: the event keeps following it.</summary>
    public void Synced(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        Log(ev, ev.IsDeleted ? CalendarChangeKind.Delete : CalendarChangeKind.Upsert);
    }

    /// <summary>
    /// Logs a change of the (tracked) event's permissions — overrides or <c>has_overrides</c> — as <c>acl</c>: sync
    /// clients re-resolve the event; for viewers whose level dropped to <c>none</c> it is a delete.
    /// </summary>
    /// <param name="before">The event's overrides before the change (<see cref="CalendarChange.OverridesBefore"/>).</param>
    public void AclChanged(Event ev, IEnumerable<EventOverride> before)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(before);
        Log(ev.CalendarId, ev.Id, CalendarChangeKind.Acl).OverridesBefore = LoggedOverrides.Serialize(before);
    }

    /// <summary>Logs a move of the (tracked) event from <paramref name="sourceCalendarId"/>: <c>delete</c> there, <c>upsert</c> in its new calendar.</summary>
    public void Moved(Event ev, Guid sourceCalendarId)
    {
        ArgumentNullException.ThrowIfNull(ev);
        MarkLocallyModified(ev);
        Log(sourceCalendarId, ev.Id, CalendarChangeKind.Delete);
        Log(ev, CalendarChangeKind.Upsert);
    }

    /// <summary>Stages a new exception of the (tracked) series <paramref name="series"/>.</summary>
    public void AddException(Event series, EventExceptionEntry exception)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(exception);
        exception.EventId = series.Id;
        series.Exceptions.Add(exception);
        db.EventExceptions.Add(exception);
    }

    /// <summary>Stages the removal of an exception of the (tracked) series <paramref name="series"/>.</summary>
    public void RemoveException(Event series, EventExceptionEntry exception)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(exception);
        series.Exceptions.Remove(exception);
        db.EventExceptions.Remove(exception);
    }

    /// <summary>Moves a (tracked) exception from <paramref name="from"/> to the series <paramref name="to"/> (split).</summary>
    public static void MoveException(EventExceptionEntry exception, Event from, Event to)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        from.Exceptions.Remove(exception);
        to.Exceptions.Add(exception);
        exception.EventId = to.Id;
    }

    /// <summary>Logs a change of an existing event; unless only its permissions changed, its reminders are recomputed after the commit.</summary>
    private void Log(Event ev, CalendarChangeKind change)
    {
        Log(ev.CalendarId, ev.Id, change);
        if (change != CalendarChangeKind.Acl)
        {
            jobs.Enqueue(ProcessRemindersJob.Type, new ProcessRemindersJob(ev.Id));
        }
    }

    private void MarkLocallyModified(Event ev)
    {
        if (ev.IcsSubscriptionId is not null)
        {
            ev.LocallyModifiedAt = clock.Now();
        }
    }

    private CalendarChange Log(Guid calendarId, Guid eventId, CalendarChangeKind change)
    {
        var row = new CalendarChange { CalendarId = calendarId, EventId = eventId, Change = change, At = clock.Now() };
        db.CalendarChanges.Add(row);
        return row;
    }
}

/// <summary>The JSON of <see cref="CalendarChange.OverridesBefore"/>.</summary>
internal static class LoggedOverrides
{
    public static string Serialize(IEnumerable<EventOverride> overrides) =>
        JsonSerializer.Serialize(overrides.Select(o => new Entry(o.Principal.Type, o.Principal.Id, o.Principal.MinRole, o.Level)));

    public static IReadOnlyList<EventOverride> Parse(string json) =>
        [.. JsonSerializer.Deserialize<List<Entry>>(json)!.Select(e => new EventOverride(Principal.Create(e.Type, e.Id, e.MinRole), e.Level))];

    /// <summary>Enums as numbers, like their columns.</summary>
    private sealed record Entry(PrincipalType Type, Guid? Id, GroupRole? MinRole, EventLevel Level);
}
