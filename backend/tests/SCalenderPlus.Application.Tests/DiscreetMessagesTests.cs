using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Core.Groups;

namespace SCalenderPlus.Application.Tests;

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
            Options.Create(new BrandOptions { DiscreetMessages = discreet })).InvitationNotice(locale, Inviter, Group, GroupRole.Member, "tok"));

        Assert.DoesNotContain(Inviter, Notice(discreet: true), StringComparison.Ordinal);
        Assert.DoesNotContain(Group, Notice(discreet: true), StringComparison.Ordinal);
        Assert.Contains(Inviter, Notice(discreet: false), StringComparison.Ordinal);
        Assert.Contains(Group, Notice(discreet: false), StringComparison.Ordinal);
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
            accounts.DeletionScheduled(to, Person, locale, "Europe/Berlin", _at),
            accounts.AccountDeleted(to, Person, locale),
            groups.Invitation(to, locale, Inviter, Group, GroupRole.Member, "tok", _at),
        ];
    }
}
