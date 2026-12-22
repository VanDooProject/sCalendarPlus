using System.Globalization;
using NodaTime;

namespace SCalendarPlus.Application.Common;

/// <summary>
/// Dates in emails and notifications (en, de). The names are here and not taken from <see cref="CultureInfo"/>: the
/// container images have no ICU, so asking .NET for a culture throws there.
/// </summary>
internal static class DateTexts
{
    private static readonly string[] _weekdaysEn = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private static readonly string[] _weekdaysDe = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];
    private static readonly string[] _monthsEn = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] _monthsDe = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];

    /// <summary><c>Mon, 2 Nov 2026</c>, <c>Mo, 02.11.2026</c>.</summary>
    public static string Short(LocalDate date, bool german)
    {
        var weekday = (int)date.DayOfWeek - 1;
        return german
            ? string.Create(CultureInfo.InvariantCulture, $"{_weekdaysDe[weekday]}, {date.Day:00}.{date.Month:00}.{date.Year}")
            : string.Create(CultureInfo.InvariantCulture, $"{_weekdaysEn[weekday]}, {date.Day} {_monthsEn[date.Month - 1][..3]} {date.Year}");
    }

    /// <summary><c>November 2, 2026</c>, <c>2. November 2026</c>.</summary>
    public static string Long(LocalDate date, bool german) => german
        ? string.Create(CultureInfo.InvariantCulture, $"{date.Day}. {_monthsDe[date.Month - 1]} {date.Year}")
        : string.Create(CultureInfo.InvariantCulture, $"{_monthsEn[date.Month - 1]} {date.Day}, {date.Year}");
}
