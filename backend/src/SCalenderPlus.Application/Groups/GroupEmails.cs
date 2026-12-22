using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Core.Groups;

namespace SCalenderPlus.Application.Groups;

/// <summary>
/// Group invitation emails (en, de) and invite links. Links point to the web app route <see cref="InvitePath"/>
/// below <c>App:PublicBaseUrl</c> (<c>?token=…</c>); the app posts the token to <c>POST /api/v1/invites/accept</c>
/// after sign-in (and sign-up plus email verification for new users).
/// </summary>
public sealed class GroupEmails(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    private BrandOptions Brand => brand.Value;

    public const string InvitePath = "/invite";

    public Uri InviteLink(string token)
    {
        var baseUrl = new Uri(options.Value.PublicBaseUrl.TrimEnd('/') + "/");
        return new Uri(new Uri(baseUrl, InvitePath.TrimStart('/')), "?token=" + Uri.EscapeDataString(token));
    }

    public EmailMessage Invitation(string to, string locale, string inviterName, string groupName, GroupRole role, string token, Instant expiresAt)
    {
        var url = InviteLink(token);
        var german = string.Equals(locale, "de", StringComparison.Ordinal);
        var expires = expiresAt.ToDateTimeOffset().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var template = Brand.DiscreetMessages ? DiscreetInvitation(german, expires, url) : german
            ? new EmailTemplate(
                Brand,
                $"Einladung in die Gruppe „{groupName}“",
                [
                    "Hallo,",
                    $"{inviterName} lädt dich als {RoleName(role, german)} in die Gruppe „{groupName}“ bei {Brand.ProductName} ein.",
                    $"Die Einladung gilt bis {expires} und nur für diese E-Mail-Adresse: Melde dich mit ihr an oder registriere dich und bestätige sie – danach bist du automatisch Mitglied.",
                    "Wenn du die Einladung nicht erwartet hast, ignoriere diese E-Mail.",
                ],
                new EmailAction("Einladung annehmen", url))
            : new EmailTemplate(
                Brand,
                $"Invitation to the group “{groupName}”",
                [
                    "Hi,",
                    $"{inviterName} invites you to join the group “{groupName}” on {Brand.ProductName} as {RoleName(role, german)}.",
                    $"The invitation is valid until {expires} and only for this email address: sign in with it, or sign up and confirm it — you join automatically afterwards.",
                    "If you did not expect this invitation, ignore this email.",
                ],
                new EmailAction("Accept invitation", url));
        return template.Render(to);
    }

    /// <summary>Names neither the inviter nor the group; both are shown after opening the link.</summary>
    private EmailTemplate DiscreetInvitation(bool german, string expires, Uri url) => german
        ? new EmailTemplate(
            Brand,
            "Du hast eine neue Einladung",
            [
                "Hallo,",
                $"du hast eine Einladung bei {Brand.ProductName}. Von wem sie ist und wofür, siehst du, wenn du den Link öffnest.",
                $"Die Einladung gilt bis {expires} und nur für diese E-Mail-Adresse: Melde dich mit ihr an oder registriere dich und bestätige sie.",
                "Wenn du die Einladung nicht erwartet hast, ignoriere diese E-Mail.",
            ],
            new EmailAction("Einladung ansehen", url))
        : new EmailTemplate(
            Brand,
            "You have a new invitation",
            [
                "Hi,",
                $"you have an invitation on {Brand.ProductName}. Open the link to see who it is from and what it is for.",
                $"The invitation is valid until {expires} and only for this email address: sign in with it, or sign up and confirm it.",
                "If you did not expect this invitation, ignore this email.",
            ],
            new EmailAction("View invitation", url));

    /// <summary>The same invitation as a notification of the invited account; the link only works for the invited address.</summary>
    public EmailTemplate InvitationNotice(string locale, string inviterName, string groupName, GroupRole role, string token)
    {
        var german = string.Equals(locale, "de", StringComparison.Ordinal);
        var discreet = german
            ? new EmailTemplate(Brand, "Du hast eine neue Einladung", ["Von wem sie ist und wofür, siehst du, wenn du den Link öffnest."], new EmailAction("Einladung ansehen", InviteLink(token)))
            : new EmailTemplate(Brand, "You have a new invitation", ["Open the link to see who it is from and what it is for."], new EmailAction("View invitation", InviteLink(token)));

        return german
            ? new EmailTemplate(
                Brand,
                $"Einladung in die Gruppe „{groupName}“",
                [$"{inviterName} lädt dich als {RoleName(role, german)} ein."],
                new EmailAction("Einladung annehmen", InviteLink(token)))
            { Discreet = discreet }
            : new EmailTemplate(
                Brand,
                $"Invitation to the group “{groupName}”",
                [$"{inviterName} invites you to join as {RoleName(role, german)}."],
                new EmailAction("Accept invitation", InviteLink(token)))
            { Discreet = discreet };
    }

    private static string RoleName(GroupRole role, bool german) => (role, german) switch
    {
        (GroupRole.Owner, true) => "Eigentümer:in",
        (GroupRole.Admin, true) => "Admin",
        (GroupRole.Member, true) => "Mitglied",
        (GroupRole.Viewer, true) => "Leser:in",
        (GroupRole.Owner, false) => "an owner",
        (GroupRole.Admin, false) => "an admin",
        (GroupRole.Member, false) => "a member",
        _ => "a viewer",
    };
}
