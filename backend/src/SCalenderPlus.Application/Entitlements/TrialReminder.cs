using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;

namespace SCalenderPlus.Application.Entitlements;

/// <summary>An account to remind of its trial's end.</summary>
public sealed record TrialReminderRecipient(Guid Id, string Email, string DisplayName, string Locale, string TimeZone);

/// <summary>Which accounts still need the trial-end reminder (<c>users.trial_reminder_sent_at</c>).</summary>
public interface ITrialReminderStore
{
    /// <summary>
    /// Accounts created after <paramref name="createdAfter"/> and up to <paramref name="createdUntil"/> that were not
    /// reminded yet, have a confirmed email address and are not scheduled for deletion.
    /// </summary>
    Task<IReadOnlyList<TrialReminderRecipient>> PendingAsync(Instant createdAfter, Instant createdUntil, CancellationToken cancellationToken = default);

    /// <summary>Marks the account as reminded; false when it already was (or is gone). Executes at once, in the ambient transaction.</summary>
    Task<bool> TryMarkAsync(Guid userId, Instant now, CancellationToken cancellationToken = default);
}

/// <summary>
/// Daily: emails every account whose reverse trial ends within <see cref="DaysBefore"/> days, once per account
/// (plans.md "Reverse trial"). Accounts with a paid plan have no trial left and get nothing. The mark and the queued
/// email commit together, so a retried run never sends twice.
/// </summary>
public sealed class TrialReminderJobHandler(
    IAppDbContext db,
    ITrialReminderStore accounts,
    IEntitlementService entitlements,
    IEmailOutbox outbox,
    TrialEmails emails,
    IClock clock,
    IOptions<BillingOptions> billing,
    IOptions<PlansOptions> plans,
    IOptions<EmailOptions> email) : IJobHandler
{
    public const string JobType = "trial.remind";

    /// <summary>Days before the trial's end; the web app's banner uses the same number.</summary>
    public const int DaysBefore = 7;

    public string Type => JobType;

    public async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        // A trial no longer than the notice would be announced as ending on its first day.
        if (!email.Value.Enabled || !PlanResolution.HasTrial(billing.Value.Provider, plans.Value) || plans.Value.TrialDays <= DaysBefore)
        {
            return;
        }

        var now = clock.GetCurrentInstant();
        var trialDays = plans.Value.TrialDays;
        var pending = await accounts.PendingAsync(
            now - Duration.FromDays(trialDays),
            now - Duration.FromDays(trialDays - DaysBefore),
            cancellationToken).ConfigureAwait(false);

        foreach (var account in pending)
        {
            var plan = await entitlements.GetAsync(account.Id, cancellationToken).ConfigureAwait(false);
            if (plan.TrialEndsAt is not { } endsAt)
            {
                continue; // paid meanwhile
            }

            await db.InTransactionAsync(async ct =>
            {
                if (!await accounts.TryMarkAsync(account.Id, now, ct).ConfigureAwait(false))
                {
                    return false;
                }

                outbox.Queue(emails.TrialEnding(account, endsAt));
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
            db.ClearTracked();
        }
    }
}

/// <summary>Emails about the reverse trial (en, de).</summary>
public sealed class TrialEmails(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    private static readonly LocalDatePattern _germanDate = LocalDatePattern.Create("d. MMMM uuuu", CultureInfo.GetCultureInfo("de-DE"));
    private static readonly LocalDatePattern _englishDate = LocalDatePattern.Create("MMMM d, uuuu", CultureInfo.GetCultureInfo("en-US"));

    public EmailMessage TrialEnding(TrialReminderRecipient account, Instant endsAt)
    {
        ArgumentNullException.ThrowIfNull(account);
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(account.TimeZone) ?? DateTimeZone.Utc;
        var date = endsAt.InZone(zone).Date;
        var url = new Uri(options.Value.PublicBaseUrl.TrimEnd('/') + "/");
        var product = brand.Value.ProductName;
        var template = string.Equals(account.Locale, "de", StringComparison.Ordinal)
            ? new EmailTemplate(
                brand.Value,
                "Deine Pro-Testphase endet bald",
                [
                    $"Hallo {account.DisplayName},",
                    $"deine Pro-Testphase bei {product} endet am {_germanDate.Format(date)}. Danach gelten die Limits des Free-Tarifs.",
                    "Es wird nichts gelöscht: Kalender, Termine und eigene Berechtigungen bleiben, auch über den Limits. Nur neue kannst du dann erst wieder anlegen, wenn du unter dem Limit bist.",
                ],
                new EmailAction($"{product} öffnen", url))
            : new EmailTemplate(
                brand.Value,
                "Your Pro trial ends soon",
                [
                    $"Hi {account.DisplayName},",
                    $"your Pro trial of {product} ends on {_englishDate.Format(date)}. After that the Free plan's limits apply.",
                    "Nothing is deleted: calendars, events and custom permissions stay, even above the limits. You just can't add new ones until you are below the limit.",
                ],
                new EmailAction($"Open {product}", url));
        return template.Render(account.Email, account.DisplayName);
    }
}
