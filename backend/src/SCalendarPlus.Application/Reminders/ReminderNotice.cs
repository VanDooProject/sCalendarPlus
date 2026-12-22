using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Application.Reminders;

/// <summary>
/// Texts about events in notifications (en, de).
/// </summary>
public sealed class ReminderNotice(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    public BrandOptions Brand => brand.Value;

    public EmailTemplate Render(UserSummary user, DueReminder due)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(due);
        var german = IsGerman(user);
        var zone = ZoneOf(user);
        List<string> paragraphs = [When(due.Times, user)];
        if (!string.IsNullOrWhiteSpace(due.Location))
        {
            paragraphs.Add(due.Location);
        }

        var day = due.Times.StartDate ?? due.StartUtc.InZone(zone).Date;
        return new EmailTemplate(
            Brand,
            (german ? "Erinnerung: " : "Reminder: ") + due.Title,
            paragraphs,
            new EmailAction(german ? "Im Kalender ansehen" : "Open in calendar", DayLink(day)))
        {
            Discreet = new EmailTemplate(
                Brand,
                german ? "Erinnerung" : "Reminder",
                [When(due.Times, user)],
                new EmailAction(german ? "Im Kalender ansehen" : "Open in calendar", DayLink(day))),
        };
    }

    /// <summary>The web app's calendar on <paramref name="day"/>.</summary>
    public Uri DayLink(LocalDate day) =>
        new($"{options.Value.PublicBaseUrl.TrimEnd('/')}/calendar?view=day&date={day.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture)}");

    /// <summary><c>Mon, 2 Nov 2026, 18:00 – 20:00</c> in the user's zone, on the 12-hour clock only if chosen in the profile; all-day events as dates.</summary>
    public static string When(EventTimes times, UserSummary user)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(user);
        var german = IsGerman(user);
        var zone = ZoneOf(user);
        var twelveHours = user.TimeFormat == "12h";
        if (times.AllDay)
        {
            var first = times.StartDate!.Value;
            var last = times.EndDate!.Value.PlusDays(-1);
            return first == last ? DateTexts.Short(first, german) : $"{DateTexts.Short(first, german)} – {DateTexts.Short(last, german)}";
        }

        var start = times.StartUtc.InZone(zone).LocalDateTime;
        var end = times.EndUtc.InZone(zone).LocalDateTime;
        var from = $"{DateTexts.Short(start.Date, german)}, {Time(start, twelveHours)}";
        return start == end ? from
            : start.Date == end.Date ? $"{from} – {Time(end, twelveHours)}"
            : $"{from} – {DateTexts.Short(end.Date, german)}, {Time(end, twelveHours)}";
    }

    public static bool IsGerman(UserSummary user) => string.Equals(user?.Locale, "de", StringComparison.Ordinal);

    public static DateTimeZone ZoneOf(UserSummary user) =>
        DateTimeZoneProviders.Tzdb.GetZoneOrNull(user?.TimeZone ?? "UTC") ?? DateTimeZone.Utc;

    private static string Time(LocalDateTime time, bool twelveHours) =>
        time.ToString(twelveHours ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
}
