using NodaTime;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Core.Tests.Events;

public sealed class ReminderScheduleTests
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];

    [Fact]
    public void Single_events_are_due_once()
    {
        var ev = Timed(new LocalDateTime(2026, 11, 2, 18, 0)); // 17:00 UTC

        Assert.Equal(Utc(2026, 11, 2, 16, 45), ReminderSchedule.Next(ev, 15, _berlin, Utc(2026, 11, 1, 0, 0)));
        Assert.Null(ReminderSchedule.Next(ev, 15, _berlin, Utc(2026, 11, 2, 16, 45))); // due now is not "next"
        Assert.Single(ReminderSchedule.Between(ev, 15, _berlin, Utc(2026, 11, 2, 16, 45), Utc(2026, 11, 2, 16, 45)));
        Assert.Equal(Utc(2026, 11, 2, 17, 0), ReminderSchedule.Next(ev, -540, _berlin, Utc(2026, 11, 1, 0, 0))); // was all-day once
    }

    [Fact]
    public void Series_keep_the_local_time_across_dst_and_follow_their_exceptions()
    {
        var ev = Series(Timed(new LocalDateTime(2026, 10, 19, 18, 0)), "FREQ=WEEKLY");

        Assert.Equal(Utc(2026, 10, 19, 15, 0), ReminderSchedule.Next(ev, 60, _berlin, Utc(2026, 10, 19, 0, 0)));
        Assert.Equal(Utc(2026, 10, 26, 16, 0), ReminderSchedule.Next(ev, 60, _berlin, Utc(2026, 10, 20, 0, 0))); // winter time

        ev.Exceptions.Add(new EventExceptionEntry { Id = Guid.NewGuid(), RecurrenceId = new LocalDateTime(2026, 10, 26, 18, 0), Cancelled = true });
        Assert.Equal(Utc(2026, 11, 2, 16, 0), ReminderSchedule.Next(ev, 60, _berlin, Utc(2026, 10, 20, 0, 0)));
    }

    [Fact]
    public void All_day_events_start_at_midnight_in_the_users_zone()
    {
        var ev = new Event { Id = Guid.NewGuid(), Title = "Tournament" };
        ev.SetTimes(EventTimes.AllDayEvent(new LocalDate(2026, 11, 2), new LocalDate(2026, 11, 3))!);
        var newYork = DateTimeZoneProviders.Tzdb["America/New_York"];
        var before = Utc(2026, 10, 1, 0, 0);

        Assert.Equal(Utc(2026, 11, 1, 8, 0), ReminderSchedule.Next(ev, 900, _berlin, before)); // 09:00 the day before
        Assert.Equal(Utc(2026, 11, 2, 8, 0), ReminderSchedule.Next(ev, -540, _berlin, before)); // 09:00 on the day
        Assert.Equal(Utc(2026, 11, 2, 14, 0), ReminderSchedule.Next(ev, -540, newYork, before));
    }

    [Fact]
    public void Rare_series_are_found_and_ended_series_stop()
    {
        var yearly = Series(Timed(new LocalDateTime(2026, 11, 2, 18, 0)), "FREQ=YEARLY");
        Assert.Equal(Utc(2027, 11, 2, 17, 0), ReminderSchedule.Next(yearly, 0, _berlin, Utc(2026, 11, 3, 0, 0)));

        var leap = Series(Timed(new LocalDateTime(2096, 2, 29, 18, 0)), "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29");
        var now = Utc(2026, 1, 1, 0, 0);
        Assert.Equal(now + ReminderSchedule.Recheck, ReminderSchedule.Next(leap, 0, _berlin, now)); // beyond the horizon: look again

        var ended = Series(Timed(new LocalDateTime(2026, 11, 2, 18, 0)), "FREQ=DAILY;COUNT=3");
        Assert.Null(ReminderSchedule.Next(ended, 0, _berlin, Utc(2026, 11, 5, 0, 0)));
    }

    [Fact]
    public void Cancelled_and_deleted_events_have_none()
    {
        var ev = Timed(new LocalDateTime(2026, 11, 2, 18, 0));
        ev.Status = EventStatus.Cancelled;
        Assert.Null(ReminderSchedule.Next(ev, 0, _berlin, Utc(2026, 11, 1, 0, 0)));

        ev.Status = EventStatus.Confirmed;
        ev.DeletedAt = Utc(2026, 11, 1, 0, 0);
        Assert.Null(ReminderSchedule.Next(ev, 0, _berlin, Utc(2026, 11, 1, 0, 0)));
    }

    private static Instant Utc(int year, int month, int day, int hour, int minute) => Instant.FromUtc(year, month, day, hour, minute);

    private static Event Timed(LocalDateTime start)
    {
        var ev = new Event { Id = Guid.NewGuid(), Title = "Training" };
        ev.SetTimes(EventTimes.Timed(start, start.PlusHours(2), _berlin)!);
        return ev;
    }

    private static Event Series(Event ev, string rrule)
    {
        ev.Rrule = rrule;
        ev.RefreshSeriesBounds();
        return ev;
    }
}
