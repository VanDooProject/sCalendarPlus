using NodaTime;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Users;

namespace SCalendarPlus.Application.Digests;

/// <summary>The text of a digest (en, de): one section per kind of change, one paragraph per event.</summary>
public sealed class DigestNotice(ReminderNotice notice)
{
    /// <summary>Events listed per digest; the rest is only counted.</summary>
    public const int MaxListed = 40;

    public EmailTemplate Render(UserSummary user, EventChangeList changes, Instant now)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(changes);
        var german = ReminderNotice.IsGerman(user);
        var zone = ReminderNotice.ZoneOf(user);
        var listed = changes.Items.Take(MaxListed).ToList();
        List<string> paragraphs = [];
        foreach (var section in listed.GroupBy(c => c.Kind).OrderBy(g => g.Key))
        {
            paragraphs.Add(Heading(section.Key, german));
            paragraphs.AddRange(section.Select(c => $"• {c.Title}{(c.Repeats ? german ? " (Serie)" : " (series)" : string.Empty)}\n{ReminderNotice.When(c.Times, user)} · {c.CalendarName}"));
        }

        var more = changes.Items.Count - listed.Count;
        if (more > 0 || changes.Truncated)
        {
            paragraphs.Add((german, changes.Truncated) switch
            {
                (true, false) => $"… und {more} weitere.",
                (true, true) => $"… und mehr als {more} weitere.",
                (false, false) => $"… and {more} more.",
                (false, true) => $"… and more than {more} others.",
            });
        }

        var subject = german ? "Neues in deinen Kalendern" : "What changed in your calendars";
        var action = new EmailAction(german ? "Kalender öffnen" : "Open calendar", notice.DayLink(now.InZone(zone).Date));
        return new EmailTemplate(notice.Brand, subject, paragraphs, action)
        {
            Discreet = new EmailTemplate(notice.Brand, subject, [german ? "Was sich geändert hat, siehst du in der App." : "Open the app to see what changed."], action),
        };
    }

    private static string Heading(EventChangeKind kind, bool german) => (kind, german) switch
    {
        (EventChangeKind.Added, true) => "NEU",
        (EventChangeKind.Changed, true) => "GEÄNDERT",
        (EventChangeKind.Removed, true) => "ABGESAGT ODER GELÖSCHT",
        (EventChangeKind.Added, false) => "NEW",
        (EventChangeKind.Changed, false) => "CHANGED",
        _ => "CANCELLED OR DELETED",
    };
}
