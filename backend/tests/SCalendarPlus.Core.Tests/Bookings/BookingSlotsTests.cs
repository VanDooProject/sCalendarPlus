using NodaTime;
using SCalendarPlus.Core.Bookings;

namespace SCalendarPlus.Core.Tests.Bookings;

/// <summary>Free slots of booking pages: opening hours minus busy times with buffers (docs/architecture/booking.md).</summary>
public sealed class BookingSlotsTests
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
    private static readonly LocalDate _monday = new(2026, 11, 2);
    private static readonly Instant _before = At(new LocalDate(2026, 11, 1), 12);

    [Fact]
    public void Offers_every_slot_that_fits_into_the_opening_hours()
    {
        Assert.Equal(["09:00", "10:00", "11:00"], Starts(Page(9, 12)));
    }

    [Fact]
    public void Offers_a_slot_only_with_30_minutes_free_before_and_1_hour_after()
    {
        var page = Page(8, 18);
        page.SlotIntervalMinutes = 30;
        page.BufferBeforeMinutes = 30;
        page.BufferAfterMinutes = 60;

        // Busy 12:00–13:00: an appointment must end by 11:00 and may start from 13:30.
        Assert.Equal(
            ["08:00", "08:30", "09:00", "09:30", "10:00", "13:30", "14:00", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00"],
            Starts(page, new BusyTime(At(_monday, 12), At(_monday, 13))));
    }

    [Fact]
    public void Without_buffers_slots_touch_busy_times()
    {
        Assert.Equal(["09:00", "11:00"], Starts(Page(9, 12), new BusyTime(At(_monday, 10), At(_monday, 11))));
    }

    [Fact]
    public void Buffers_of_an_earlier_appointment_keep_applying()
    {
        // The page has no buffers any more, but the 11:00 appointment was booked with 30 min before and 1 h after.
        var booked = new BusyTime(At(_monday, 11), At(_monday, 12), Duration.FromMinutes(30), Duration.FromHours(1));

        Assert.Equal(["09:00", "13:00", "14:00"], Starts(Page(9, 15), booked));
    }

    [Fact]
    public void Buffers_do_not_add_up_between_appointments()
    {
        var page = Page(9, 14);
        page.BufferBeforeMinutes = 60;
        page.BufferAfterMinutes = 60;

        // One hour between two appointments satisfies both.
        Assert.Equal(["11:00", "12:00", "13:00"], Starts(page, new BusyTime(At(_monday, 9), At(_monday, 10), Duration.FromHours(1), Duration.FromHours(1))));
    }

    [Fact]
    public void An_event_next_to_the_opening_hours_blocks_through_the_buffer()
    {
        var page = Page(9, 12);
        page.BufferBeforeMinutes = 30;

        Assert.Equal(["10:00", "11:00"], Starts(page, new BusyTime(At(_monday, 7), At(_monday, 9))));
    }

    [Fact]
    public void Respects_the_minimum_notice_and_the_horizon()
    {
        var page = Page(9, 12);
        page.MinNoticeMinutes = 120;
        Assert.Equal(["11:00"], Starts(page, At(_monday, 8) + Duration.FromMinutes(30)));

        page.MaxDaysAhead = 1;
        Assert.Empty(BookingSlots.Free(page, _berlin, _monday, _monday, At(_monday.PlusDays(-2), 12), []));
    }

    [Fact]
    public void Closes_a_day_once_its_limit_is_reached()
    {
        var page = Page(9, 12);
        page.MaxPerDay = 1;
        var booked = new BusyTime(At(_monday, 9), At(_monday, 10), CountsOn: _monday);

        Assert.Empty(Starts(page, booked));
        page.MaxPerDay = 2;
        Assert.Equal(["10:00", "11:00"], Starts(page, booked));
    }

    [Fact]
    public void Date_hours_replace_the_weekly_ones()
    {
        var page = Page(9, 12);
        page.Hours = page.Hours with { Dates = [new DateHours(_monday, [new MinuteRange(15 * 60, 16 * 60)]), new DateHours(_monday.PlusDays(7), [])] };

        Assert.Equal(["15:00"], Starts(page));
        Assert.Empty(BookingSlots.Free(page, _berlin, _monday.PlusDays(7), _monday.PlusDays(7), _before, []));
    }

    [Fact]
    public void Clock_changes_neither_repeat_nor_skip_slots()
    {
        var page = Page(0, 24);
        page.Hours = new BookingHours(new Dictionary<IsoDayOfWeek, IReadOnlyList<MinuteRange>> { [IsoDayOfWeek.Sunday] = [new MinuteRange(0, 1440)] }, []);
        var october = new LocalDate(2026, 10, 25); // 25 hours
        var march = new LocalDate(2027, 3, 28); // 23 hours

        var autumn = BookingSlots.Free(page, _berlin, october, october, At(october.PlusDays(-1), 12), []);
        Assert.Equal(25, autumn.Count);
        Assert.Equal(25, autumn.Distinct().Count());
        Assert.Equal(23, BookingSlots.Free(page, _berlin, march, march, At(march.PlusDays(-1), 12), []).Count);
    }

    [Fact]
    public void Ranges_are_sorted_and_merged()
    {
        Assert.Equal(
            [new MinuteRange(540, 1020), new MinuteRange(1080, 1140)],
            MinuteRange.Normalize([new(720, 1020), new(1080, 1140), new(540, 720), new(600, 660)]));
    }

    [Theory]
    [InlineData("09:30", 570)]
    [InlineData("24:00", 1440)]
    [InlineData("24:01", null)]
    [InlineData("9:30", null)]
    [InlineData("09:60", null)]
    [InlineData("+9:00", null)]
    public void Parses_times(string text, int? minutes)
    {
        Assert.Equal(minutes is not null, MinuteRange.TryParse(text, out var parsed));
        if (minutes is not null)
        {
            Assert.Equal(minutes, parsed);
            Assert.Equal(text, MinuteRange.Format(parsed));
        }
    }

    [Theory]
    [InlineData("first-call", true)]
    [InlineData("a1b", true)]
    [InlineData("ab", false)]
    [InlineData("-abc", false)]
    [InlineData("a--b", false)]
    [InlineData("Abc", false)]
    [InlineData("a/b", false)]
    public void Checks_slugs(string slug, bool valid) => Assert.Equal(valid, BookingPage.IsValidSlug(slug));

    private static BookingPage Page(int from, int to) => new()
    {
        DurationMinutes = 60,
        SlotIntervalMinutes = 60,
        MaxDaysAhead = 60,
        Hours = new BookingHours(new Dictionary<IsoDayOfWeek, IReadOnlyList<MinuteRange>> { [IsoDayOfWeek.Monday] = [new MinuteRange(from * 60, to * 60)] }, []),
    };

    private static Instant At(LocalDate date, int hour) => date.At(new LocalTime(hour, 0)).InZoneStrictly(_berlin).ToInstant();

    private static string[] Starts(BookingPage page, params BusyTime[] busy) => Starts(page, _before, busy);

    private static string[] Starts(BookingPage page, Instant now, params BusyTime[] busy) =>
        [.. BookingSlots.Free(page, _berlin, _monday, _monday, now, busy).Select(s => s.Start.InZone(_berlin).ToString("HH:mm", null))];
}
