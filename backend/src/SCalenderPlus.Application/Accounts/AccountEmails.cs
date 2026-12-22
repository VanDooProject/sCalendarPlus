using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;

namespace SCalenderPlus.Application.Accounts;

/// <summary>
/// Transactional emails of the account flows (verify email, reset password, sign-up of a taken address) in the
/// user's locale (en, de). Links point to routes of the web app below <c>App:PublicBaseUrl</c>
/// (<see cref="VerifyEmailPath"/>, <see cref="ResetPasswordPath"/>); the app posts the query values to the api.
/// </summary>
public sealed class AccountEmails(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    private BrandOptions Brand => brand.Value;

    /// <summary>Web app route that confirms an email address: <c>?userId=…&amp;token=…</c> → <c>POST /api/v1/auth/confirm-email</c>.</summary>
    public const string VerifyEmailPath = "/verify-email";

    /// <summary>Web app route of the new-password form: <c>?userId=…&amp;token=…</c> → <c>POST /api/v1/auth/reset-password</c>.</summary>
    public const string ResetPasswordPath = "/reset-password";

    /// <summary>Web app route that finishes a Google/Microsoft login: <c>?token=…</c> → <c>POST /api/v1/auth/external/confirm</c>.</summary>
    public const string ExternalLoginPath = "/login/external";

    public const string LoginPath = "/login";

    /// <summary>Web app route with the account's danger zone (security settings): cancel a scheduled deletion there.</summary>
    public const string AccountSettingsPath = "/settings/security";
    public const string ForgotPasswordPath = "/forgot-password";

    public EmailMessage EmailConfirmation(string to, string displayName, string locale, Guid userId, string token)
    {
        var url = Link(VerifyEmailPath, userId, token);
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                "Bestätige deine E-Mail-Adresse",
                [Brand.Greeting(displayName, german: true), $"bitte bestätige deine E-Mail-Adresse für {Brand.ProductName}. Erst danach kannst du andere einladen und Kalender teilen.", "Wenn du kein Konto angelegt hast, ignoriere diese E-Mail."],
                new EmailAction("E-Mail-Adresse bestätigen", url))
            : new EmailTemplate(
                Brand,
                "Confirm your email address",
                [Brand.Greeting(displayName, german: false), $"please confirm your email address for {Brand.ProductName}. You need a confirmed address to invite others and share calendars.", "If you did not create an account, ignore this email."],
                new EmailAction("Confirm email address", url));
        return template.Render(to, displayName);
    }

    public EmailMessage PasswordReset(string to, string displayName, string locale, Guid userId, string token)
    {
        var url = Link(ResetPasswordPath, userId, token);
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                "Passwort zurücksetzen",
                [Brand.Greeting(displayName, german: true), $"jemand (hoffentlich du) möchte das Passwort deines {Brand.ProductName}-Kontos zurücksetzen. Der Link ist einen Tag gültig.", "Wenn du das nicht warst, ignoriere diese E-Mail; dein Passwort bleibt unverändert."],
                new EmailAction("Neues Passwort festlegen", url))
            : new EmailTemplate(
                Brand,
                "Reset your password",
                [Brand.Greeting(displayName, german: false), $"someone (hopefully you) asked to reset the password of your {Brand.ProductName} account. The link is valid for one day.", "If this wasn't you, ignore this email; your password stays unchanged."],
                new EmailAction("Choose a new password", url));
        return template.Render(to, displayName);
    }

    /// <summary>Sent instead of a second account when someone signs up with a registered address (no user enumeration).</summary>
    public EmailMessage AlreadyRegistered(string to, string displayName, string locale)
    {
        var url = new Uri(BaseUrl, ForgotPasswordPath);
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                "Du hast bereits ein Konto",
                [Brand.Greeting(displayName, german: true), $"jemand hat versucht, mit dieser E-Mail-Adresse ein neues {Brand.ProductName}-Konto anzulegen. Du hast bereits eines – melde dich einfach an.", "Passwort vergessen? Über den Link kannst du ein neues festlegen. Wenn du das nicht warst, ignoriere diese E-Mail."],
                new EmailAction("Passwort zurücksetzen", url))
            : new EmailTemplate(
                Brand,
                "You already have an account",
                [Brand.Greeting(displayName, german: false), $"someone tried to create a new {Brand.ProductName} account with this email address. You already have one, so just sign in.", "Forgot your password? Use the link to choose a new one. If this wasn't you, ignore this email."],
                new EmailAction("Reset password", url));
        return template.Render(to, displayName);
    }

    /// <summary>Proves that whoever signed in at <paramref name="provider"/> reads this mailbox; the same whether or not it has an account.</summary>
    public EmailMessage ExternalLoginConfirmation(string to, string displayName, string locale, string provider, string token)
    {
        var url = new Uri(new Uri(BaseUrl, ExternalLoginPath.TrimStart('/')), "?token=" + Uri.EscapeDataString(token));
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                $"Bestätige deine Anmeldung mit {provider}",
                [Brand.Greeting(displayName, german: true), $"jemand (hoffentlich du) meldet sich bei {Brand.ProductName} mit einem {provider}-Konto an, das diese E-Mail-Adresse angibt. Bestätige, dass sie dir gehört. Öffne den Link im selben Browser, in dem du begonnen hast; er ist eine Stunde gültig.", "Wenn du das nicht warst, ignoriere diese E-Mail."],
                new EmailAction("Anmeldung bestätigen", url))
            : new EmailTemplate(
                Brand,
                $"Confirm your {provider} login",
                [Brand.Greeting(displayName, german: false), $"someone (hopefully you) is signing in to {Brand.ProductName} with a {provider} account that states this email address. Confirm that it is yours. Open the link in the same browser you started in; it is valid for one hour.", "If this wasn't you, ignore this email."],
                new EmailAction("Confirm login", url));
        return template.Render(to, displayName);
    }

    /// <summary>Confirms a deletion request: the date the account goes (in the user's zone) and how to keep it.</summary>
    public EmailMessage DeletionScheduled(string to, string displayName, string locale, string timeZone, Instant purgeAt)
    {
        var url = new Uri(BaseUrl, AccountSettingsPath.TrimStart('/'));
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(timeZone) ?? DateTimeZone.Utc;
        var date = purgeAt.InZone(zone).Date;
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                "Dein Konto wird gelöscht",
                [
                    Brand.Greeting(displayName, german: true),
                    $"du hast die Löschung deines {Brand.ProductName}-Kontos beantragt. Am {_germanDate.Format(date)} löschen wir es endgültig mit deinen persönlichen Kalendern, Feed-Links und Einstellungen. Deine Kalender-Abos liefern ab sofort keine Termine mehr, und API-Tokens und App-Passwörter funktionieren nicht mehr.",
                    "Bis dahin kannst du die Löschung jederzeit abbrechen: melde dich an und wähle in den Kontoeinstellungen „Löschung abbrechen“.",
                    "Wenn du das nicht warst, melde dich an, brich die Löschung ab und ändere dein Passwort.",
                ],
                new EmailAction("Löschung abbrechen", url))
            : new EmailTemplate(
                Brand,
                "Your account will be deleted",
                [
                    Brand.Greeting(displayName, german: false),
                    $"you asked us to delete your {Brand.ProductName} account. On {_englishDate.Format(date)} we delete it for good, with your personal calendars, feed links and settings. Your calendar subscriptions stop delivering events now, and API tokens and app passwords stop working.",
                    "Until then you can cancel at any time: sign in and choose \"Cancel deletion\" in your account settings.",
                    "If this wasn't you, sign in, cancel the deletion and change your password.",
                ],
                new EmailAction("Cancel deletion", url));
        return template.Render(to, displayName);
    }

    /// <summary>The last email to the address: the account is gone.</summary>
    public EmailMessage AccountDeleted(string to, string displayName, string locale)
    {
        var template = IsGerman(locale)
            ? new EmailTemplate(
                Brand,
                "Dein Konto wurde gelöscht",
                [Brand.Greeting(displayName, german: true), $"dein {Brand.ProductName}-Konto und deine persönlichen Daten wurden gelöscht. Geteilte Kalender von Gruppen bleiben für ihre Mitglieder erhalten.", "Danke, dass du dabei warst."])
            : new EmailTemplate(
                Brand,
                "Your account has been deleted",
                [Brand.Greeting(displayName, german: false), $"your {Brand.ProductName} account and your personal data have been deleted. Group calendars you shared stay with their members.", "Thank you for having been with us."]);
        return template.Render(to, displayName);
    }

    private static readonly LocalDatePattern _germanDate = LocalDatePattern.Create("d. MMMM uuuu", CultureInfo.GetCultureInfo("de-DE"));
    private static readonly LocalDatePattern _englishDate = LocalDatePattern.Create("MMMM d, uuuu", CultureInfo.GetCultureInfo("en-US"));

    private Uri BaseUrl => new(options.Value.PublicBaseUrl.TrimEnd('/') + "/");

    private Uri Link(string path, Guid userId, string token) =>
        new(new Uri(BaseUrl, path.TrimStart('/')), $"?userId={userId}&token={Uri.EscapeDataString(token)}");

    private static bool IsGerman(string? locale) => string.Equals(locale, "de", StringComparison.Ordinal);
}
