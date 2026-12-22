using System.Globalization;
using NodaTime;
using SCalendarPlus.Application.Common;

namespace SCalendarPlus.Application.Tests;

public sealed class DateTextsTests
{
    /// <summary>The container images have no ICU. If tests ran with it, they would miss code that asks for a culture.</summary>
    [Fact]
    public void Tests_run_without_cultures_like_the_container_images() =>
        Assert.Throws<CultureNotFoundException>(() => CultureInfo.GetCultureInfo("de-DE"));

    [Theory]
    [InlineData(2026, 3, 1, "Sun, 1 Mar 2026", "So, 01.03.2026", "March 1, 2026", "1. März 2026")]
    [InlineData(2026, 5, 4, "Mon, 4 May 2026", "Mo, 04.05.2026", "May 4, 2026", "4. Mai 2026")]
    [InlineData(2026, 12, 31, "Thu, 31 Dec 2026", "Do, 31.12.2026", "December 31, 2026", "31. Dezember 2026")]
    public void Dates_are_written_in_both_languages(int year, int month, int day, string shortEn, string shortDe, string longEn, string longDe)
    {
        var date = new LocalDate(year, month, day);

        Assert.Equal(shortEn, DateTexts.Short(date, german: false));
        Assert.Equal(shortDe, DateTexts.Short(date, german: true));
        Assert.Equal(longEn, DateTexts.Long(date, german: false));
        Assert.Equal(longDe, DateTexts.Long(date, german: true));
    }
}
