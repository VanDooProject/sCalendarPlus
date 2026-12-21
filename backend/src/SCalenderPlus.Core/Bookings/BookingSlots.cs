using NodaTime;

namespace SCalenderPlus.Core.Bookings;

/// <summary>An appointment that can be booked.</summary>
public readonly record struct BookingSlot(Instant Start, Instant End);

/// <summary>
/// A time that is taken. Appointments made through booking pages also carry the buffers they were booked with, so
/// a later one keeps the distance the earlier one asked for.
/// </summary>
/// <param name="CountsOn">The day it counts against the page's daily limit; null for everything else.</param>
public readonly record struct BusyTime(Instant Start, Instant End, Duration BufferBefore = default, Duration BufferAfter = default, LocalDate? CountsOn = null);

/// <summary>Computes the free slots of a booking page (pure; busy times are given).</summary>
public static class BookingSlots
{
    /// <summary>
    /// The free slots starting on <paramref name="from"/> … <paramref name="to"/> (inclusive, days in the page's zone),
    /// by start. Starts are <see cref="BookingPage.SlotIntervalMinutes"/> apart in elapsed time from the start of each
    /// opening range, so clock changes neither repeat nor skip one. A slot is free when nothing busy overlaps it
    /// extended by the page's buffers, and it does not reach into the buffers of an earlier appointment.
    /// </summary>
    public static IReadOnlyList<BookingSlot> Free(BookingPage page, DateTimeZone zone, LocalDate from, LocalDate to, Instant now, IReadOnlyCollection<BusyTime> busy)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(busy);

        var duration = Duration.FromMinutes(page.DurationMinutes);
        var interval = Duration.FromMinutes(page.SlotIntervalMinutes);
        var before = Duration.FromMinutes(page.BufferBeforeMinutes);
        var after = Duration.FromMinutes(page.BufferAfterMinutes);
        var earliest = now + Duration.FromMinutes(page.MinNoticeMinutes);
        var today = now.InZone(zone).Date;
        var perDay = busy.Where(b => b.CountsOn is not null).CountBy(b => b.CountsOn!.Value).ToDictionary();

        var slots = new List<BookingSlot>();
        var last = LocalDate.Min(to, today.PlusDays(page.MaxDaysAhead));
        for (var date = LocalDate.Max(from, today); date <= last; date = date.PlusDays(1))
        {
            if (page.MaxPerDay is { } max && perDay.GetValueOrDefault(date) >= max)
            {
                continue;
            }

            foreach (var range in page.Hours.On(date))
            {
                var open = At(date, range.Start, zone);
                var close = At(date, range.End, zone);
                var near = busy.Where(b => b.Start - Duration.Max(b.BufferBefore, after) < close && b.End + Duration.Max(b.BufferAfter, before) > open).ToList();
                for (var start = open; start + duration <= close; start += interval)
                {
                    var slot = new BookingSlot(start, start + duration);
                    if (start >= earliest && !near.Exists(b => Blocks(b, slot, before, after)))
                    {
                        slots.Add(slot);
                    }
                }
            }
        }

        return slots;
    }

    private static bool Blocks(BusyTime busy, BookingSlot slot, Duration before, Duration after) =>
        busy.Start < slot.End + Duration.Max(after, busy.BufferBefore)
        && busy.End > slot.Start - Duration.Max(before, busy.BufferAfter);

    private static Instant At(LocalDate date, int minutes, DateTimeZone zone) =>
        zone.AtLeniently(date.AtMidnight().PlusMinutes(minutes)).ToInstant();
}
