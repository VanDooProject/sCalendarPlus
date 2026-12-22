using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Events;

/// <summary>
/// The write side of the event choke point (permissions.md §8): the only place besides
/// <see cref="EventQueryService"/> that touches <c>IAppDbContext.Events</c> and <c>EventExceptions</c>
/// (architecture test). It adds new rows (events, exceptions of a series), removes exceptions and appends the
/// sync log (<c>calendar_changes</c>) and the revisions (<c>event_revisions</c>) for every change; changes of loaded events are tracked by the context (the
/// query service loads them, with their exceptions, for update). Permission checks happen before, in the use cases.
/// Exception changes are logged as an <c>upsert</c> of their series (sync clients fetch the series resource).
/// Staged only: the caller's <c>SaveChangesAsync</c> commits rows, log and audit together.
/// </summary>
public sealed class EventWriter(IAppDbContext db, IActorContext actor, IClock clock)
{
    /// <summary>Stages a new event and its <c>upsert</c> log row.</summary>
    public void Add(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        db.Events.Add(ev);
        Log(ev, CalendarChangeKind.Upsert);
    }

    /// <summary>
    /// Logs a change of a (tracked) event — <c>upsert</c>, or <c>delete</c> once it is soft-deleted — and adds its
    /// revision (<see cref="EventRevision"/>). Call it in the transaction of the change, after changing the event and
    /// its exceptions and before saving.
    /// </summary>
    public Task ChangedAsync(Event ev, CancellationToken cancellationToken) => ChangedAsync(ev, null, cancellationToken);

    /// <inheritdoc cref="ChangedAsync(Event, CancellationToken)"/>
    /// <param name="restoredFrom">The revision the event was restored to, if any.</param>
    public async Task ChangedAsync(Event ev, int? restoredFrom, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ev);
        Log(ev, ev.IsDeleted ? CalendarChangeKind.Delete : CalendarChangeKind.Upsert);

        // Concurrent changes number their revisions one after another; the later one then fails on the event's version.
        await db.LockRowsAsync(LockedTable.Events, [ev.Id], exclusive: true, cancellationToken).ConfigureAwait(false);
        var last = await db.EventRevisions.Where(r => r.EventId == ev.Id).MaxAsync(r => (int?)r.Revision, cancellationToken).ConfigureAwait(false);
        if (last is null)
        {
            // Not saved yet: the database still has the state before this change.
            var before = await db.Events.AsNoTracking().Include(e => e.Exceptions).SingleAsync(e => e.Id == ev.Id, cancellationToken).ConfigureAwait(false);
            var untouched = before.UpdatedAt == before.CreatedAt;
            db.EventRevisions.Add(new EventRevision
            {
                EventId = ev.Id,
                Revision = 1,
                Snapshot = EventSnapshot.Serialize(before),
                ActorUserId = untouched ? before.CreatorUserId : null,
                ActorKind = untouched && before.CreatorUserId is null ? RevisionActorKind.System : RevisionActorKind.User,
                CreatedAt = before.UpdatedAt,
            });
            last = 1;
        }

        if (ev.IsDeleted)
        {
            return; // the content is unchanged
        }

        var by = actor.Current;
        var number = last.Value + 1;
        db.EventRevisions.Add(new EventRevision
        {
            EventId = ev.Id,
            Revision = number,
            Snapshot = EventSnapshot.Serialize(ev),
            ActorUserId = by.UserId,
            ActorKind = by.Kind == AuditActorKind.User ? RevisionActorKind.User : RevisionActorKind.System,
            RestoredFrom = restoredFrom,
            CreatedAt = ev.UpdatedAt,
        });
        if (number > EventRevision.MaxPerEvent)
        {
            await db.EventRevisions.Where(r => r.EventId == ev.Id && r.Revision <= number - EventRevision.MaxPerEvent).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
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

    private void Log(Event ev, CalendarChangeKind change) => Log(ev.CalendarId, ev.Id, change);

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
