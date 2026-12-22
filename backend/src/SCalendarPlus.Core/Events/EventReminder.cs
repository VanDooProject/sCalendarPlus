using NodaTime;

namespace SCalendarPlus.Core.Events;

/// <summary>
/// A user's own reminder of an event (<c>event_reminders</c>, data-model.md §4), for every occurrence of a series. It
/// says when, not how: the user's notification settings decide the channels.
/// </summary>
public sealed class EventReminder
{
    /// <summary>Reminders of one user per event.</summary>
    public const int MaxPerEvent = 5;

    /// <summary>Four weeks.</summary>
    public const int MaxMinutesBefore = 40_320;

    /// <summary>All-day events only: up to 23:59 on the day itself.</summary>
    public const int MinMinutesBeforeAllDay = -1439;

    public Guid EventId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>
    /// Minutes before the start. All-day events start at midnight in the user's time zone, counted on the wall clock:
    /// 900 is 09:00 the day before, −540 is 09:00 on the day.
    /// </summary>
    public int MinutesBefore { get; set; }

    /// <summary>
    /// When to look at the reminder next: its next due time (for very distant occurrences an earlier check), null
    /// when nothing is left. Derived from the event; recomputed after every change of it.
    /// </summary>
    public Instant? NextFireAt { get; set; }
}

/// <summary>An occurrence a reminder is due for.</summary>
/// <param name="FireAt">When the reminder is due.</param>
/// <param name="StartUtc">The start for this user (all-day: midnight in their zone).</param>
public sealed record DueReminder(Instant FireAt, Instant StartUtc, EventTimes Times, string Title, string? Location);

/// <summary>When reminders are due (pure; the event's exceptions must be loaded).</summary>
public static class ReminderSchedule
{
    /// <summary>Without an occurrence in the last horizon, unlimited or longer series are looked at again after this time.</summary>
    public static readonly Duration Recheck = Duration.FromDays(365);

    /// <summary>Successive search windows from now: most series have an occurrence in the first one.</summary>
    private static readonly Duration[] _horizons = [Duration.FromDays(62), Duration.FromDays(800), Duration.FromDays(3700)];

    /// <summary>All-day bounds are padded by 14 h and reminders shift by up to a day: search a little wider, then filter.</summary>
    private static readonly Duration _margin = Duration.FromDays(2);

    /// <summary>The reminders due in <c>[from, to]</c>, by due time; cancelled occurrences have none.</summary>
    public static IReadOnlyList<DueReminder> Between(Event ev, int minutesBefore, DateTimeZone userZone, Instant from, Instant to)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(userZone);
        if (to < from)
        {
            return [];
        }

        var candidates = ev.IsSeries
            ? ev.Occurrences(from + Duration.FromMinutes(minutesBefore) - _margin, to + Duration.FromMinutes(minutesBefore) + _margin).Items
                .Where(o => o.Status != EventStatus.Cancelled)
                .Select(o => Due(o.Times, o.Title, o.Location, minutesBefore, userZone))
            : ev.Status == EventStatus.Cancelled ? [] : [Due(ev.Times, ev.Title, ev.Location, minutesBefore, userZone)];
        return [.. candidates.Where(d => d.FireAt >= from && d.FireAt <= to).OrderBy(d => d.FireAt)];
    }

    /// <summary>The next time after <paramref name="now"/> to look at the reminder; null when no occurrence is left.</summary>
    public static Instant? Next(Event ev, int minutesBefore, DateTimeZone userZone, Instant now)
    {
        ArgumentNullException.ThrowIfNull(ev);
        if (ev.IsDeleted)
        {
            return null;
        }

        var after = now + Duration.Epsilon;
        if (!ev.IsSeries)
        {
            return Between(ev, minutesBefore, userZone, after, Instant.MaxValue) is [var only, ..] ? only.FireAt : null;
        }

        var from = after;
        foreach (var horizon in _horizons)
        {
            var to = now + horizon;
            if (Between(ev, minutesBefore, userZone, from, to) is [var next, ..])
            {
                return next.FireAt;
            }

            if (ev.SeriesUntilUtc is { } until && until + _margin + Duration.FromMinutes(Math.Abs(minutesBefore)) < to)
            {
                return null;
            }

            from = to;
        }

        return now + Recheck;
    }

    private static DueReminder Due(EventTimes times, string title, string? location, int minutesBefore, DateTimeZone userZone)
    {
        if (!times.AllDay)
        {
            // A negative value is left over from when the event was all-day: remind at the start.
            return new(times.StartUtc - Duration.FromMinutes(Math.Max(0, minutesBefore)), times.StartUtc, times, title, location);
        }

        var midnight = times.StartDate!.Value.AtMidnight();
        return new(
            userZone.AtLeniently(midnight.PlusMinutes(-minutesBefore)).ToInstant(),
            userZone.AtLeniently(midnight).ToInstant(),
            times,
            title,
            location);
    }
}
