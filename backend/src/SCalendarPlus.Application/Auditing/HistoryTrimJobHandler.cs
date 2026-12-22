using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.Auditing;

/// <summary>
/// Daily deletion of old audit entries (docs/architecture/data-model.md §8): the history of calendars, events and
/// groups, and earlier versions of events, beyond the plan of its billing subject, everything else after <see cref="OtherEntries"/>. After a downgrade
/// the history keeps the old plan's length for <see cref="DowngradeGrace"/>, so a new subscription brings it back;
/// until then it is only hidden.
/// </summary>
public sealed partial class HistoryTrimJobHandler(
    IAppDbContext db,
    IAuditStore audit,
    EventWriter events,
    IEntitlementService entitlements,
    IUserDirectory users,
    IOptions<BillingOptions> billing,
    IOptions<PlansOptions> plans,
    IClock clock,
    ILogger<HistoryTrimJobHandler> logger) : IJobHandler
{
    public const string JobType = "history.trim";

    public static readonly Duration DowngradeGrace = Duration.FromDays(30);

    /// <summary>Accounts (sign-ins, password changes) and subscriptions: no part of any plan.</summary>
    public static readonly Duration OtherEntries = Duration.FromDays(365);

    public string Type => JobType;

    public async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var now = clock.GetCurrentInstant();
        var history = await TrimHistoryAsync(now, cancellationToken).ConfigureAwait(false);
        var other = await audit.DeleteOtherAsync(now - OtherEntries, cancellationToken).ConfigureAwait(false);
        LogTrimmed(logger, history, other);
    }

    private async Task<int> TrimHistoryAsync(Instant now, CancellationToken cancellationToken)
    {
        if (Enum.GetValues<Plan>().Min(p => plans.Value.For(p).HistoryDays) is not { } shortest)
        {
            return 0;
        }

        var deleted = 0;
        foreach (var subject in await audit.SubjectsWithHistoryBeforeAsync(now - Duration.FromDays(shortest), cancellationToken).ConfigureAwait(false))
        {
            if (await HistoryDaysAsync(subject, now, cancellationToken).ConfigureAwait(false) is { } days)
            {
                // Versions first: the entries are how the subject is found again if this is interrupted.
                var before = now - Duration.FromDays(days);
                await events.TrimHistoryAsync(subject, before, cancellationToken).ConfigureAwait(false);
                deleted += await audit.DeleteHistoryAsync(subject, before, cancellationToken).ConfigureAwait(false);
            }
        }

        return deleted;
    }

    /// <summary>The most generous of the current plan and those that ended within the grace period; null = unlimited.</summary>
    private async Task<int?> HistoryDaysAsync(Guid subjectId, Instant now, CancellationToken cancellationToken)
    {
        var graceStart = now - DowngradeGrace;
        var days = new List<int?> { (await entitlements.GetAsync(subjectId, cancellationToken).ConfigureAwait(false)).Limits.HistoryDays };
        if (billing.Value.Provider != BillingProvider.None)
        {
            var ended = await db.Subscriptions.AsNoTracking()
                .Where(s => s.SubjectId == subjectId && s.AddOn == null && s.EntitledUntil > graceStart)
                .Select(s => s.Plan).ToListAsync(cancellationToken).ConfigureAwait(false);
            ended.AddRange(await db.PlanGrants.AsNoTracking()
                .Where(g => g.SubjectId == subjectId && g.AddOn == null && (g.RevokedAt ?? g.EndsAt) > graceStart)
                .Select(g => g.Plan).ToListAsync(cancellationToken).ConfigureAwait(false));
            days.AddRange(ended.Select(p => plans.Value.For(p).HistoryDays));

            var createdAt = await users.CreatedAtAsync(subjectId, cancellationToken).ConfigureAwait(false);
            if (PlanResolution.TrialEndsAt(billing.Value.Provider, plans.Value, createdAt) > graceStart)
            {
                days.Add(plans.Value.Pro.HistoryDays);
            }
        }

        return days.Contains(null) ? null : days.Max();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {History} history entries beyond the plans and {Other} other audit entries")]
    private static partial void LogTrimmed(ILogger logger, int history, int other);
}
