using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Reminders;

/// <summary>
/// Personal event reminders. Setting them needs <c>read</c> on the event and changes nothing for others. The worker
/// queues a <c>reminder.process</c> job per event with due reminders (<see cref="EnqueueDueAsync"/>); every change of an
/// event stages the same job (<see cref="EventWriter"/>), which also recomputes the due times. Whether the user may
/// still read the event, and its times, are looked up when the reminder is sent.
/// </summary>
public sealed class ReminderService(
    IAppDbContext db,
    EventQueryService queries,
    IUserDirectory users,
    IUserNotifier notifier,
    ReminderNotice notice,
    IJobScheduler jobs,
    IClock clock)
{
    /// <summary>Events queued per tick; the rest follows with the next one.</summary>
    public const int MaxEventsPerTick = 500;

    /// <summary>After an outage, occurrences that started longer ago than this are no longer reminded of.</summary>
    public static readonly Duration StaleAfter = Duration.FromMinutes(10);

    /// <summary>The actor's reminders of the event, in minutes before the start, ascending (<c>read</c>).</summary>
    public async Task<IReadOnlyList<int>> GetAsync(Guid actorId, Guid eventId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, eventId, cancellationToken).ConfigureAwait(false);
        return await db.EventReminders.AsNoTracking()
            .Where(r => r.EventId == eventId && r.UserId == actorId)
            .Select(r => r.MinutesBefore).OrderBy(m => m)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the actor's reminders of the event (<c>read</c>; also in frozen calendars).</summary>
    public async Task<IReadOnlyList<int>> ReplaceAsync(Guid actorId, Guid eventId, IReadOnlyCollection<int> minutesBefore, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(minutesBefore);
        var wanted = minutesBefore.Distinct().ToList();
        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(eventId, ct).ConfigureAwait(false);
            var ev = await RequireAsync(actorId, eventId, ct).ConfigureAwait(false);
            Validate(wanted, ev.AllDay);
            var user = (await users.GetAsync([actorId], ct).ConfigureAwait(false))[actorId];
            var rows = await db.EventReminders.Where(r => r.EventId == eventId && r.UserId == actorId).ToListAsync(ct).ConfigureAwait(false);
            db.EventReminders.RemoveRange(rows.Where(r => !wanted.Contains(r.MinutesBefore)));
            var now = clock.Now();
            foreach (var minutes in wanted.Except(rows.Select(r => r.MinutesBefore)))
            {
                db.EventReminders.Add(new EventReminder
                {
                    EventId = eventId,
                    UserId = actorId,
                    MinutesBefore = minutes,
                    NextFireAt = ReminderSchedule.Next(ev, minutes, ReminderNotice.ZoneOf(user), now),
                });
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return [.. wanted.Order()];
    }

    /// <summary>Queues one job per event with due reminders (worker tick; deduplicated across replicas).</summary>
    public async Task<int> EnqueueDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var due = await db.EventReminders.AsNoTracking()
            .Where(r => r.NextFireAt <= now)
            .GroupBy(r => r.EventId)
            .OrderBy(g => g.Min(r => r.NextFireAt))
            .Select(g => g.Key)
            .Take(MaxEventsPerTick)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var eventId in due)
        {
            await jobs.EnqueueUniqueAsync(ProcessRemindersJob.Type, new ProcessRemindersJob(eventId), $"{ProcessRemindersJob.Type}:{eventId}", cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return due.Count;
    }

    /// <summary>Stages a recomputation of the user's reminders (their time zone moved the start of all-day events).</summary>
    public async Task RescheduleForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var eventIds = await db.EventReminders.AsNoTracking()
            .Where(r => r.UserId == userId && r.NextFireAt != null)
            .Select(r => r.EventId).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var eventId in eventIds)
        {
            jobs.Enqueue(ProcessRemindersJob.Type, new ProcessRemindersJob(eventId));
        }
    }

    /// <summary>
    /// Sends the event's due reminders and moves each to its next occurrence, in one transaction (a repeated run sends
    /// nothing twice). Users who cannot read the event now get nothing, but keep their reminder.
    /// </summary>
    public Task ProcessAsync(Guid eventId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(eventId, ct).ConfigureAwait(false);
            var rows = await db.EventReminders.Where(r => r.EventId == eventId).ToListAsync(ct).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                return false;
            }

            var userIds = rows.Select(r => r.UserId).Distinct().ToList();
            var audience = await queries.AudienceAsync(eventId, userIds, ct).ConfigureAwait(false);
            var people = await users.GetAsync(userIds, ct).ConfigureAwait(false);
            var now = clock.Now();
            var due = new List<(UserSummary User, DueReminder Reminder)>();
            foreach (var row in rows)
            {
                if (audience is null || !people.TryGetValue(row.UserId, out var user))
                {
                    row.NextFireAt = null; // the event is deleted
                    continue;
                }

                var zone = ReminderNotice.ZoneOf(user);
                if (row.NextFireAt is { } from && from <= now && audience.Levels[row.UserId] >= EventLevel.Read)
                {
                    due.AddRange(ReminderSchedule.Between(audience.Event, row.MinutesBefore, zone, from, now)
                        .Where(d => Instant.Max(d.StartUtc, d.FireAt) > now - StaleAfter)
                        .Select(d => (user, d)));
                }

                row.NextFireAt = ReminderSchedule.Next(audience.Event, row.MinutesBefore, zone, now);
            }

            // One message per person and occurrence, also when several reminders became due during an outage; one call per
            // occurrence, so people who share a chat get it there once.
            foreach (var occurrence in due.GroupBy(d => (d.Reminder.Times.StartUtc, d.Reminder.Times.StartDate)))
            {
                var recipients = occurrence.DistinctBy(d => d.User.Id).ToDictionary(d => d.User.Id, d => d.Reminder);
                await notifier.QueueAsync(
                    recipients.Keys,
                    NotificationType.EventReminder,
                    user => notice.Render(user, recipients[user.Id]),
                    new NotificationSubject(audience!.Event.CalendarId, eventId),
                    ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private async Task<Event> RequireAsync(Guid actorId, Guid eventId, CancellationToken cancellationToken)
    {
        var view = await queries.GetAsync(actorId, eventId, cancellationToken: cancellationToken).ConfigureAwait(false);
        return AccessPolicy.Check(view.Level, EventAction.ViewDetails) == AccessCheck.Allowed
            ? view.Event
            : throw EventErrors.InsufficientLevel(EventLevel.Read, view.Level);
    }

    private static void Validate(List<int> minutesBefore, bool allDay)
    {
        if (minutesBefore.Count > EventReminder.MaxPerEvent)
        {
            throw Validation.Failed("minutesBefore", $"At most {EventReminder.MaxPerEvent} reminders per event.");
        }

        var min = allDay ? EventReminder.MinMinutesBeforeAllDay : 0;
        if (minutesBefore.Any(m => m < min || m > EventReminder.MaxMinutesBefore))
        {
            throw Validation.Failed("minutesBefore", $"Use {min} to {EventReminder.MaxMinutesBefore} minutes.");
        }
    }
}

/// <summary>Payload of <c>reminder.process</c>: send the event's due reminders and recompute all of them.</summary>
public sealed record ProcessRemindersJob(Guid EventId)
{
    public const string Type = "reminder.process";
}

internal sealed class ProcessRemindersJobHandler(ReminderService reminders) : JobHandler<ProcessRemindersJob>
{
    public override string Type => ProcessRemindersJob.Type;

    protected override Task HandleAsync(ProcessRemindersJob payload, JobContext context, CancellationToken cancellationToken) =>
        reminders.ProcessAsync(payload.EventId, cancellationToken);
}
