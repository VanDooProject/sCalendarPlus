using NodaTime;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Application.Tests;

public sealed class ReminderNoticeTests
{
    [Theory]
    [InlineData("en", "auto", "Mon, 2 Nov 2026, 09:05 – 14:30")]
    [InlineData("en", "24h", "Mon, 2 Nov 2026, 09:05 – 14:30")]
    [InlineData("en", "12h", "Mon, 2 Nov 2026, 9:05 AM – 2:30 PM")]
    [InlineData("de", "auto", "Mo, 02.11.2026, 09:05 – 14:30")]
    public void Times_use_the_clock_of_the_profile(string locale, string timeFormat, string expected)
    {
        var user = new UserSummary(Guid.NewGuid(), "mia@example.test", "Mia", locale, EmailVerified: true, "Europe/Berlin", TimeFormat: timeFormat);
        var times = EventTimes.Timed(new LocalDateTime(2026, 11, 2, 9, 5), new LocalDateTime(2026, 11, 2, 14, 30), DateTimeZoneProviders.Tzdb["Europe/Berlin"])!;

        Assert.Equal(expected, ReminderNotice.When(times, user));
    }
}
