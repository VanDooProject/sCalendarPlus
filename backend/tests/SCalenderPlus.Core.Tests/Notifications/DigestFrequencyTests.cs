using NodaTime;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Core.Tests.Notifications;

public sealed class DigestFrequencyTests
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];

    [Theory]
    [InlineData(DigestFrequency.Daily, "2026-10-24T03:59", "2026-10-24T04:00")] // summer time
    [InlineData(DigestFrequency.Daily, "2026-10-24T04:00", "2026-10-25T05:00")] // winter time from this day on
    [InlineData(DigestFrequency.Weekly, "2026-10-24T04:00", "2026-10-26T05:00")] // Monday
    [InlineData(DigestFrequency.Weekly, "2026-10-26T05:00", "2026-11-02T05:00")]
    public void Next_is_at_six_in_the_users_zone(DigestFrequency frequency, string after, string expected) =>
        Assert.Equal(Utc(expected), DigestFrequencies.Next(frequency, _berlin, Utc(after)));

    [Fact]
    public void Off_has_no_next() => Assert.Null(DigestFrequencies.Next(DigestFrequency.Off, _berlin, Utc("2026-10-24T04:00")));

    private static Instant Utc(string value) =>
        NodaTime.Text.LocalDateTimePattern.CreateWithInvariantCulture("uuuu-MM-dd'T'HH:mm").Parse(value).Value.InUtc().ToInstant();
}
