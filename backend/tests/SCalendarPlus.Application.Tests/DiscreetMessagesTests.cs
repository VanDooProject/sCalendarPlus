using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Digests;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Telegram;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;

namespace SCalendarPlus.Application.Tests;

/// <summary><c>Brand:DiscreetMessages</c>: no email names a person or a group (docs/product/editions.md §6.1).</summary>
public sealed class DiscreetMessagesTests
{
    private const string Person = "Mia Muster";
    private const string Inviter = "Olga Other";
    private const string Group = "Secret Circle";
    private static readonly Instant _at = Instant.FromUtc(2026, 12, 22, 10, 0);

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Discreet_emails_name_no_person_and_no_group(string locale)
    {
        foreach (var message in AllEmails(locale, discreet: true))
        {
            var everything = string.Join('\n', message.ToName, message.Subject, message.TextBody, message.HtmlBody);
            Assert.DoesNotContain(Person, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(Inviter, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(Group, everything, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Names_are_there_by_default(string locale) =>
        Assert.All(AllEmails(locale, discreet: false), m => Assert.True(
            m.TextBody.Contains(Person, StringComparison.Ordinal) || m.TextBody.Contains(Inviter, StringComparison.Ordinal)));

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void The_chat_notice_of_an_invitation_follows_the_setting(string locale)
    {
        string Notice(bool discreet) => TelegramHtml.Render(new GroupEmails(
            Options.Create(new AppOptions { PublicBaseUrl = "https://app.example.test/" }),
            Options.Create(new BrandOptions { DiscreetMessages = discreet })).InvitationNotice(locale, Inviter, Group, GroupRole.Member, "tok").OutsideApp(locale == "de"));

        Assert.DoesNotContain(Inviter, Notice(discreet: true), StringComparison.Ordinal);
        Assert.DoesNotContain(Group, Notice(discreet: true), StringComparison.Ordinal);
        Assert.Contains(Inviter, Notice(discreet: false), StringComparison.Ordinal);
        Assert.Contains(Group, Notice(discreet: false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Notifications_leave_the_app_without_title_place_and_calendar(string locale)
    {
        var user = new UserSummary(Guid.Empty, "someone@example.test", Person, locale, EmailVerified: true, "Europe/Berlin");
        var times = EventTimes.Timed(new LocalDateTime(2026, 12, 22, 11, 0), new LocalDateTime(2026, 12, 22, 13, 0), DateTimeZoneProviders.Tzdb["Europe/Berlin"])!;
        foreach (var discreet in new[] { true, false })
        {
            var notice = new ReminderNotice(
                Options.Create(new AppOptions { PublicBaseUrl = "https://app.example.test/" }),
                Options.Create(new BrandOptions { DiscreetMessages = discreet }));
            var reminder = Outside(notice.Render(user, new DueReminder(_at, _at, times, "Secret title", "Secret place")));
            var digest = Outside(new DigestNotice(notice).Render(user, new EventChangeList([new EventChange(EventChangeKind.Added, "Secret title", times, Repeats: false, "Secret calendar")], Truncated: false), _at));
            // A notification without its own discreet version, as a new type would be.
            var other = Outside(new EmailTemplate(notice.Brand, "Secret title", ["Secret place"]));

            Assert.All([reminder, digest, other], text => Assert.Equal(!discreet, text.Contains("Secret", StringComparison.Ordinal)));
            Assert.Contains("11:00", reminder, StringComparison.Ordinal);
        }

        string Outside(EmailTemplate template) => TelegramHtml.Render(template.OutsideApp(locale == "de"));
    }

    private static List<EmailMessage> AllEmails(string locale, bool discreet)
    {
        var app = Options.Create(new AppOptions { PublicBaseUrl = "https://app.example.test/" });
        var brand = Options.Create(new BrandOptions { DiscreetMessages = discreet });
        var accounts = new AccountEmails(app, brand);
        var groups = new GroupEmails(app, brand);
        const string to = "someone@example.test";
        return
        [
            accounts.EmailConfirmation(to, Person, locale, Guid.Empty, "tok"),
            accounts.PasswordReset(to, Person, locale, Guid.Empty, "tok"),
            accounts.AlreadyRegistered(to, Person, locale),
            accounts.ExternalLoginConfirmation(to, Person, locale, "Google", "tok"),
            accounts.DeletionScheduled(to, Person, locale, "Europe/Berlin", _at),
            accounts.AccountDeleted(to, Person, locale),
            new TrialEmails(app, brand).TrialEnding(new TrialReminderRecipient(Guid.Empty, to, Person, locale, "Europe/Berlin"), _at),
            groups.Invitation(to, locale, Inviter, Group, GroupRole.Member, "tok", _at),
        ];
    }
}
