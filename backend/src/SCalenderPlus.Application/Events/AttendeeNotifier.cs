using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Events;

/// <summary>What attendees are told about an event, or about one occurrence of a series.</summary>
/// <param name="Rule">The recurrence of a series; null for single events and occurrences.</param>
/// <param name="Until">When it is over; null = never.</param>
public sealed record EventNotice(string Title, string? Location, EventTimes Times, string? Rule, bool Cancelled, Instant? Until)
{
    public static EventNotice Of(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        return new(ev.Title, ev.Location, ev.Times, ev.Rrule, ev.Status == EventStatus.Cancelled, ev.OccursUntil);
    }

    public static EventNotice Of(EventOccurrence occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        return new(occurrence.Title, occurrence.Location, occurrence.Times, null, occurrence.Status == EventStatus.Cancelled, occurrence.Times.EndUtc);
    }

    /// <summary>Whether someone who planned to come has to know; a new title or description alone is no reason.</summary>
    public bool DiffersFrom(EventNotice other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return EventAudit.Times(Times) != EventAudit.Times(other.Times) || Location != other.Location || Rule != other.Rule || Cancelled != other.Cancelled;
    }
}

/// <summary>
/// Notifies attendees of invitations and changes (api.md "Attendees and RSVP"), staged in the unit of work of the
/// change. Whoever made the change is left out, and so is everyone who cannot read the event.
/// </summary>
public sealed class AttendeeNotifier(IAppDbContext db, EventQueryService queries, IUserDirectory users, IUserNotifier notifier, ReminderNotice notice, IClock clock)
{
    public async Task InvitedAsync(Guid actorId, Event ev, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ev);
        var subject = EventNotice.Of(ev);
        var recipients = userIds.Where(id => id != actorId).ToList();
        if (recipients.Count == 0 || IsOver(subject))
        {
            return;
        }

        var inviter = (await users.GetAsync([actorId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(actorId)?.DisplayName ?? "Someone";
        await notifier.QueueAsync(
            recipients,
            NotificationType.EventInvite,
            user => Render(
                user,
                subject,
                ReminderNotice.IsGerman(user) ? "Einladung: " : "Invitation: ",
                ReminderNotice.IsGerman(user) ? $"{inviter} lädt dich ein." : $"{inviter} invites you."),
            new NotificationSubject(ev.CalendarId, ev.Id),
            cancellationToken).ConfigureAwait(false);
    }

    /// <param name="eventId">Its attendees and access count (as stored, before the change is saved).</param>
    /// <param name="after">Null: the event was deleted (<paramref name="eventDeleted"/>) or the occurrence cancelled.</param>
    /// <param name="newEventId">The event the notification is about when it is not <paramref name="eventId"/> (split).</param>
    public async Task ChangedAsync(Guid actorId, Guid eventId, EventNotice before, EventNotice? after, Guid? newEventId = null, bool eventDeleted = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(before);
        if ((IsOver(before) && (after is null || IsOver(after))) || (after is null ? before.Cancelled : !after.DiffersFrom(before)))
        {
            return;
        }

        var attendees = await db.EventAttendees.AsNoTracking()
            .Where(a => a.EventId == eventId && a.UserId != actorId && a.Status != AttendeeStatus.Declined)
            .Select(a => a.UserId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (attendees.Count == 0 || await queries.AudienceAsync(eventId, attendees, cancellationToken).ConfigureAwait(false) is not { } audience)
        {
            return;
        }

        var cancelled = after is null || after.Cancelled;
        await notifier.QueueAsync(
            [.. attendees.Where(id => audience.Levels[id] >= EventLevel.Read)],
            NotificationType.EventChange,
            user => Render(user, after ?? before, (cancelled, ReminderNotice.IsGerman(user)) switch
            {
                (true, true) => "Abgesagt: ",
                (true, false) => "Cancelled: ",
                (false, true) => "Geändert: ",
                _ => "Changed: ",
            }),
            // The list in the app hides entries about deleted events, but this one has to stay.
            eventDeleted ? null : new NotificationSubject(audience.Event.CalendarId, newEventId ?? eventId),
            cancellationToken).ConfigureAwait(false);
    }

    private bool IsOver(EventNotice subject) => subject.Until <= clock.Now();

    private EmailTemplate Render(UserSummary user, EventNotice subject, string prefix, string? intro = null)
    {
        var german = ReminderNotice.IsGerman(user);
        var zone = ReminderNotice.ZoneOf(user);
        List<string> paragraphs = [];
        if (intro is not null)
        {
            paragraphs.Add(intro);
        }

        var when = ReminderNotice.When(subject.Times, zone, german);
        paragraphs.Add(subject.Rule is null ? when : german ? $"{when} (Serie, erster Termin)" : $"{when} (series, first date)");
        if (!string.IsNullOrWhiteSpace(subject.Location))
        {
            paragraphs.Add(subject.Location);
        }

        var day = subject.Times.StartDate ?? subject.Times.StartUtc.InZone(zone).Date;
        return new EmailTemplate(notice.Brand, prefix + subject.Title, paragraphs, new EmailAction(german ? "Im Kalender ansehen" : "Open in calendar", notice.DayLink(day)));
    }
}
