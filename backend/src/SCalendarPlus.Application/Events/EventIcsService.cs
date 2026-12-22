using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Import;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Events;

/// <summary>One calendar object (RFC 4791 §4.1) read from iCalendar text: a single event or a series with its overrides.</summary>
/// <param name="Event">The event as it would be stored in the calendar it was read for (new ids).</param>
/// <param name="Alarms">The <c>VALARM</c>s of the master, as text; null without any.</param>
/// <param name="Uid">The UID in the text (<see cref="Core.Events.Event.Uid"/> differs when it cannot be stored as is).</param>
public sealed record EventObject(Event Event, string? Alarms, string Uid);

/// <summary>
/// Events as iCalendar objects, the write path of CalDAV (ical-caldav.md §3 and §4): reads an object with the
/// parser of the ICS upload and creates an event from it, or makes an existing event equal to it. Rights, the
/// calendar freeze, audit and sync log are those of <see cref="EventService"/>. Fields iCalendar clients do not
/// know (color, overrides, cover titles) stay as they are; attendees are not supported and dropped.
/// </summary>
public sealed class EventIcsService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    AccessFence fence,
    EventService events,
    EventQueryService queries,
    EventWriter writer,
    AttendeeNotifier notifier,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>Most VEVENTs of one object (a series and its overridden occurrences).</summary>
    public const int MaxComponents = 1000;

    /// <summary>Reads <paramref name="text"/> for the calendar <paramref name="calendarId"/>.</summary>
    /// <param name="zone">The calendar's zone: floating and UTC times are placed in it.</param>
    /// <exception cref="AppException"><c>ics_invalid</c>: not exactly one event object, or one the event model cannot represent.</exception>
    public EventObject Read(string text, DateTimeZone zone, Guid calendarId, Guid creatorId)
    {
        ArgumentNullException.ThrowIfNull(text);
        var roots = IcsReader.Read(text, MaxComponents, out _, out var detail) ?? throw Invalid(detail!);
        if (roots.Count != 1)
        {
            throw Invalid("Send exactly one VCALENDAR.");
        }

        var parts = roots[0].Components.Where(c => c.Name == "VEVENT").ToList();
        var uids = parts.Select(p => p.First("UID")?.Value.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (uids is not [{ Length: > 0 } uid])
        {
            throw Invalid(parts.Count == 0 ? "The object contains no event." : "All components of an object must have the same UID.");
        }

        var master = parts.Find(p => p.First("RECURRENCE-ID") is null)
            ?? throw Invalid("Single occurrences of a series need the series itself in the object.");

        // The upload skips cancelled events; here a cancelled event is one with that status.
        var cancelled = string.Equals(master.First("STATUS")?.Value.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase);
        if (cancelled)
        {
            master.Properties.RemoveAll(p => p.Name == "STATUS");
        }

        var plan = IcsImportPlanner.Plan(roots, zone, calendarId, creatorId, clock.Now());
        if (plan.Items is not [{ Action: IcsImportAction.Create, Event: { } ev }])
        {
            throw Invalid($"The event cannot be stored ({plan.Items.Select(i => i.Reason).FirstOrDefault(r => r is not null) ?? "unsupported"}).");
        }

        if (cancelled)
        {
            ev.Status = EventStatus.Cancelled;
        }

        return new EventObject(ev, Alarms(master), IcsReader.UnescapeText(uid));
    }

    /// <summary>Creates the event in its calendar (level ≥ <c>contribute</c>; the UID must be free there).</summary>
    /// <param name="inTransaction">Runs in the creating transaction, before the save (e.g. to stage rows that name the event).</param>
    public async Task CreateAsync(Guid actorId, EventObject source, Action<Event>? inTransaction = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var ev = source.Event;
        await db.InTransactionAsync(async ct =>
        {
            await fence.ForWriteAsync(actorId, ev.CalendarId, ct).ConfigureAwait(false);
            var access = await calendars.RequireAsync(actorId, ev.CalendarId, CalendarAction.CreateEvent, cancellationToken: ct).ConfigureAwait(false);
            if (access.Calendar.FrozenAt is not null)
            {
                throw CalendarErrors.Frozen();
            }

            var subject = await CalendarAudit.BillingSubjectAsync(db, access.Calendar, ct).ConfigureAwait(false);
            await db.LockAsync(ev.CalendarId, ct).ConfigureAwait(false); // the UID check of event creation
            if (await queries.UidTakenAsync(ev.CalendarId, ev.Uid, ct).ConfigureAwait(false))
            {
                throw EventErrors.UidConflict();
            }

            writer.Add(ev);
            SetAlarms(ev.Id, actorId, null, source.Alarms);
            inTransaction?.Invoke(ev);
            audit.Record(EventAuditActions.Created, EventAuditActions.ResourceType, ev.Id.ToString(), null, EventAudit.State(ev), subject);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes the event equal to <paramref name="source"/> (level ≥ <c>edit</c>); its UID, creator and overrides stay.
    /// Returns whether anything changed: an equal object writes nothing.
    /// </summary>
    /// <param name="keepAlarms">Leave the actor's reminders alone (<see cref="EventObject.Alarms"/> is ignored).</param>
    public Task<bool> ReplaceAsync(Guid actorId, Guid eventId, EventObject source, Action<EventView>? precondition = null, bool keepAlarms = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return db.InTransactionAsync(async ct =>
        {
            var view = await events.RequireAsync(actorId, eventId, EventAction.Edit, precondition, ct).ConfigureAwait(false);
            var ev = view.Event;
            var now = clock.Now();
            var before = EventAudit.State(ev);
            var beforeExceptions = Exceptions(ev);
            var old = EventNotice.Of(ev);
            var first = RegistrationDates.FirstOf(ev);
            Overwrite(ev, source.Event, now);
            var after = EventAudit.State(ev);
            var changed = after != before || Exceptions(ev) != beforeExceptions;
            var alarms = keepAlarms ? null : await db.EventAlarms.SingleOrDefaultAsync(a => a.EventId == eventId && a.UserId == actorId, ct).ConfigureAwait(false);
            var alarmsChanged = !keepAlarms && SetAlarms(eventId, actorId, alarms, source.Alarms);
            if (!changed && !alarmsChanged)
            {
                return false;
            }

            if (changed)
            {
                ev.Sequence++;
                ev.UpdatedAt = now;
                await RegistrationDates.FollowAsync(db, ev, first, ct).ConfigureAwait(false);
                var subject = await CalendarAudit.BillingSubjectAsync(db, view.Calendar, ct).ConfigureAwait(false);
                audit.Record(EventAuditActions.Updated, EventAuditActions.ResourceType, ev.Id.ToString(), before, after, subject);
                await notifier.ChangedAsync(actorId, ev.Id, old, EventNotice.Of(ev), cancellationToken: ct).ConfigureAwait(false);
            }

            await writer.ChangedAsync(ev, ct).ConfigureAwait(false); // also for reminders alone: the user's other devices fetch them
            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw EventErrors.Changed();
            }

            return true;
        }, cancellationToken);
    }

    /// <summary>Copies what iCalendar expresses; exceptions are matched by their recurrence id, so unchanged ones keep their rows.</summary>
    /// <remarks>
    /// Cover titles are unknown to iCalendar: the event keeps its own, and an occurrence that differs in nothing else
    /// keeps its exception as long as the series still has the same occurrences.
    /// </remarks>
    private void Overwrite(Event ev, Event source, Instant now)
    {
        var sameOccurrences = Occurrences(ev) == Occurrences(source);
        ev.SetTimes(source.Times);
        ev.Title = source.Title;
        ev.Description = source.Description;
        ev.Location = source.Location;
        ev.Url = source.Url;
        ev.Status = source.Status;
        ev.Transparency = source.Transparency;
        if (!ev.Categories.SequenceEqual(source.Categories, StringComparer.Ordinal))
        {
            ev.Categories = [.. source.Categories];
        }

        ev.Rrule = source.Rrule;
        if (!ev.RDates.SequenceEqual(source.RDates))
        {
            ev.RDates = [.. source.RDates];
        }

        // Cancelled occurrences are written as EXDATEs, so they come back as such: keep their exceptions.
        var excluded = source.ExDates.ToHashSet();
        foreach (var exception in ev.Exceptions.ToList())
        {
            var match = source.Exceptions.Find(x => x.RecurrenceId == exception.RecurrenceId);
            if (exception.Cancelled && match is null && excluded.Remove(exception.RecurrenceId))
            {
                continue;
            }

            if (match is null && sameOccurrences && exception.CoverTitle is not null && !excluded.Contains(exception.RecurrenceId))
            {
                match = new EventExceptionEntry { RecurrenceId = exception.RecurrenceId };
            }

            if (match is null)
            {
                writer.RemoveException(ev, exception);
            }
            else if (Text(match) != Text(exception))
            {
                Copy(match, exception);
                exception.UpdatedAt = now;
            }
        }

        var exdates = excluded.Order().ToList();
        if (!ev.ExDates.SequenceEqual(exdates))
        {
            ev.ExDates = exdates;
        }

        foreach (var added in source.Exceptions.Where(x => ev.Exceptions.TrueForAll(e => e.RecurrenceId != x.RecurrenceId)).ToList())
        {
            var exception = new EventExceptionEntry { Id = Guid.CreateVersion7(), RecurrenceId = added.RecurrenceId, CreatedAt = now, UpdatedAt = now };
            Copy(added, exception);
            writer.AddException(ev, exception);
        }

        ev.RefreshSeriesBounds();
    }

    private static string Occurrences(Event ev) => string.Create(
        CultureInfo.InvariantCulture,
        $"{ev.AllDay}|{ev.StartLocal}|{ev.StartDate}|{ev.TimeZone}|{ev.StartUtc}|{ev.Rrule}|{string.Join(',', ev.RDates)}");

    private static void Copy(EventExceptionEntry source, EventExceptionEntry target)
    {
        target.Cancelled = source.Cancelled;
        target.Title = source.Title;
        target.Description = source.Description;
        target.Location = source.Location;
        target.Status = source.Status;
        target.Transparency = source.Transparency;
        target.Move(source.IsMoved
            ? new EventTimes(source.StartDate is not null, source.StartLocal, source.EndLocal, source.StartDate, source.EndDate, null, source.StartUtc!.Value, source.EndUtc!.Value, [])
            : null);
    }

    /// <summary>A comparable form of the exceptions (audit states only count them).</summary>
    private static string Exceptions(Event ev) => string.Join('\n', ev.Exceptions.OrderBy(x => x.RecurrenceId).Select(Text));

    private static string Text(EventExceptionEntry x) => string.Create(
        CultureInfo.InvariantCulture,
        $"{x.RecurrenceId}|{x.Cancelled}|{x.Title}|{x.Description is null}{x.Description}|{x.Location is null}{x.Location}|{x.Status}|{x.Transparency}|{x.StartUtc}|{x.EndUtc}");

    private bool SetAlarms(Guid eventId, Guid userId, EventAlarms? stored, string? alarms)
    {
        if (stored?.Alarms == alarms)
        {
            return false;
        }

        if (alarms is null)
        {
            db.EventAlarms.Remove(stored!);
        }
        else if (stored is null)
        {
            db.EventAlarms.Add(new EventAlarms { EventId = eventId, UserId = userId, Alarms = alarms, UpdatedAt = clock.Now() });
        }
        else
        {
            stored.Alarms = alarms;
            stored.UpdatedAt = clock.Now();
        }

        return true;
    }

    private static string? Alarms(IcsComponent master)
    {
        var alarms = master.Components.Where(c => c.Name == "VALARM").ToList();
        if (alarms.Count == 0)
        {
            return null;
        }

        var text = new Feeds.IcsWriter();
        alarms.ForEach(a => text.Component(a));
        return text.ToString() is { Length: <= EventAlarms.MaxLength } result ? result : null;
    }

    private static AppException Invalid(string detail) => new(ErrorCodes.IcsInvalid, detail);
}
