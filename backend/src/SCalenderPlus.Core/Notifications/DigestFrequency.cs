using NodaTime;

namespace SCalenderPlus.Core.Notifications;

/// <summary>How often a user gets a summary of what changed in their calendars.</summary>
public enum DigestFrequency
{
    /// <summary>Never (default).</summary>
    Off,

    Daily,

    /// <summary>On Mondays.</summary>
    Weekly,
}

/// <summary>Wire names and the schedule of <see cref="DigestFrequency"/>.</summary>
public static class DigestFrequencies
{
    /// <summary>When digests are sent, in the user's time zone.</summary>
    public static readonly LocalTime SendAt = new(6, 0);

    public static string Format(DigestFrequency frequency) => frequency switch
    {
        DigestFrequency.Off => "off",
        DigestFrequency.Daily => "daily",
        DigestFrequency.Weekly => "weekly",
        _ => throw new ArgumentOutOfRangeException(nameof(frequency), frequency, "Unknown digest frequency."),
    };

    public static bool TryParse(string? value, out DigestFrequency frequency)
    {
        (var known, frequency) = value switch
        {
            "off" => (true, DigestFrequency.Off),
            "daily" => (true, DigestFrequency.Daily),
            "weekly" => (true, DigestFrequency.Weekly),
            _ => (false, default),
        };
        return known;
    }

    /// <summary>The first digest after <paramref name="after"/>; null when off.</summary>
    public static Instant? Next(DigestFrequency frequency, DateTimeZone zone, Instant after)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (frequency == DigestFrequency.Off)
        {
            return null;
        }

        var day = after.InZone(zone).Date;
        while (true)
        {
            var at = day.At(SendAt).InZoneLeniently(zone).ToInstant();
            if (at > after && (frequency == DigestFrequency.Daily || day.DayOfWeek == IsoDayOfWeek.Monday))
            {
                return at;
            }

            day = day.PlusDays(1);
        }
    }
}
