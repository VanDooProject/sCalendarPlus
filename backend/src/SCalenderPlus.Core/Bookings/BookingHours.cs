using System.Globalization;
using NodaTime;

namespace SCalenderPlus.Core.Bookings;

/// <summary>A range of a day in minutes since midnight (wall clock); <see cref="End"/> is exclusive, 1440 = midnight.</summary>
public readonly record struct MinuteRange(int Start, int End)
{
    public const int MinutesPerDay = 24 * 60;

    public bool IsValid => Start >= 0 && Start < End && End <= MinutesPerDay;

    /// <summary><c>HH:mm</c>; <c>24:00</c> is the end of the day.</summary>
    public static string Format(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"{minutes / 60:00}:{minutes % 60:00}");

    public static bool TryParse(string? value, out int minutes)
    {
        minutes = 0;
        if (value is not { Length: 5 } || value[2] != ':'
            || !int.TryParse(value.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(value.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            || minute > 59)
        {
            return false;
        }

        minutes = (hour * 60) + minute;
        return minutes <= MinutesPerDay;
    }

    /// <summary>Sorted, with overlapping and touching ranges merged (a slot may span 9–12 and 12–17).</summary>
    public static IReadOnlyList<MinuteRange> Normalize(IEnumerable<MinuteRange> ranges)
    {
        var merged = new List<MinuteRange>();
        foreach (var range in ranges.OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End)
            {
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, range.End) };
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }
}

/// <summary>The hours of one date, replacing the weekly ones; no ranges = closed.</summary>
public sealed record DateHours(LocalDate Date, IReadOnlyList<MinuteRange> Ranges);

/// <summary>Opening hours of a booking page: per weekday, with exceptions for single dates.</summary>
public sealed record BookingHours(IReadOnlyDictionary<IsoDayOfWeek, IReadOnlyList<MinuteRange>> Weekly, IReadOnlyList<DateHours> Dates)
{
    public const int MaxRangesPerDay = 12;
    public const int MaxDates = 366;

    public static BookingHours Empty { get; } = new(new Dictionary<IsoDayOfWeek, IReadOnlyList<MinuteRange>>(), []);

    public IReadOnlyList<MinuteRange> On(LocalDate date) =>
        Dates.FirstOrDefault(d => d.Date == date)?.Ranges ?? Weekly.GetValueOrDefault(date.DayOfWeek) ?? [];
}
