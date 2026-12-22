using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>An account to remind of its trial's end.</summary>
public sealed record TrialReminderRecipient(Guid Id, string Email, string DisplayName, string Locale, string TimeZone);

/// <summary>Which accounts still need the trial-end reminder (<c>users.trial_reminder_sent_at</c>).</summary>
public interface ITrialReminderStore
{
    /// <summary>
    /// Accounts created after <paramref name="createdAfter"/> and up to <paramref name="createdUntil"/> that were not
    /// reminded yet, have a confirmed email address and are neither suspended nor scheduled for deletion.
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
                continue; // paid or given a plan meanwhile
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
            db.StopTracking();
        }
    }
}

/// <summary>Emails about the reverse trial (en, de).</summary>
public sealed class TrialEmails(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    public EmailMessage TrialEnding(TrialReminderRecipient account, Instant endsAt)
    {
        ArgumentNullException.ThrowIfNull(account);
        var zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(account.TimeZone) ?? DateTimeZone.Utc;
        var date = endsAt.InZone(zone).Date;
        var url = new Uri(options.Value.PublicBaseUrl.TrimEnd('/') + "/settings/billing");
        var product = brand.Value.ProductName;
        var template = string.Equals(account.Locale, "de", StringComparison.Ordinal)
            ? new EmailTemplate(
                brand.Value,
                "Deine Pro-Testphase endet bald",
                [
                    brand.Value.Greeting(account.DisplayName, german: true),
                    $"deine Pro-Testphase bei {product} endet am {DateTexts.Long(date, german: true)}. Danach gelten die Limits des Free-Tarifs.",
                    "Es wird nichts gelöscht. Was über den Limits liegt, wird aber schreibgeschützt, bis du upgradest oder Platz schaffst. Welche Kalender und Gruppen aktiv bleiben, kannst du selbst wählen.",
                ],
                new EmailAction("Tarif und Nutzung ansehen", url))
            : new EmailTemplate(
                brand.Value,
                "Your Pro trial ends soon",
                [
                    brand.Value.Greeting(account.DisplayName, german: false),
                    $"your Pro trial of {product} ends on {DateTexts.Long(date, german: false)}. After that the Free plan's limits apply.",
                    "Nothing is deleted. But whatever is above the limits becomes read-only until you upgrade or make room. You can choose which calendars and groups stay active.",
                ],
                new EmailAction("See plan and usage", url));
        return template.Render(account.Email, account.DisplayName);
    }
}
