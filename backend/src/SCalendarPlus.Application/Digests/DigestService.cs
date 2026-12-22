using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Digests;

/// <summary>
/// Daily or weekly summaries of the events that were added, changed or removed in the calendars a user sees and has
/// not hidden, and of events shared with them. What they may read is decided when the summary is built.
/// </summary>
public sealed class DigestService(
    IAppDbContext db,
    EventQueryService events,
    IUserDirectory users,
    IEntitlementService entitlements,
    IUserNotifier notifier,
    DigestNotice notice,
    IJobScheduler jobs,
    IClock clock)
{
    public const int MaxUsersPerTick = 500;

    /// <summary>Changes stamped just before the summary may still be uncommitted; they go into the next one.</summary>
    private static readonly Duration _margin = Duration.FromMinutes(1);

    /// <summary>Free has weekly digests only (plans.md); after a downgrade daily ones become weekly.</summary>
    public static DigestFrequency Allowed(Plan plan, DigestFrequency wanted) =>
        plan == Plan.Free && wanted == DigestFrequency.Daily ? DigestFrequency.Weekly : wanted;

    /// <summary>Queues one job per user whose digest is due (worker tick; deduplicated across replicas).</summary>
    public async Task<int> EnqueueDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var due = await db.NotificationPreferences.AsNoTracking()
            .Where(p => p.DigestNextAt <= now)
            .OrderBy(p => p.DigestNextAt)
            .Select(p => p.UserId)
            .Take(MaxUsersPerTick)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var userId in due)
        {
            await jobs.EnqueueUniqueAsync(BuildDigestJob.Type, new BuildDigestJob(userId), $"{BuildDigestJob.Type}:{userId}", cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return due.Count;
    }

    /// <summary>Sends the user's due digest and schedules the next one in one transaction; nothing is sent when nothing changed.</summary>
    public Task BuildAsync(Guid userId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(userId, ct).ConfigureAwait(false);
            var now = clock.Now();
            var preferences = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId && p.DigestNextAt <= now, ct).ConfigureAwait(false);
            if (preferences is null || (await users.GetAsync([userId], ct).ConfigureAwait(false)).GetValueOrDefault(userId) is not { } user)
            {
                return false; // turned off meanwhile, or sent by a previous run of this job
            }

            var until = now - _margin;
            var changes = await events.ChangesAsync(userId, preferences.DigestSince ?? until, until, now, ct).ConfigureAwait(false);
            if (changes.Items.Count > 0)
            {
                await notifier.QueueAsync([userId], NotificationType.Digest, u => notice.Render(u, changes, now), cancellationToken: ct).ConfigureAwait(false);
            }

            var plan = (await entitlements.GetAsync(userId, ct).ConfigureAwait(false)).Plan;
            preferences.DigestSince = until;
            preferences.DigestNextAt = DigestFrequencies.Next(Allowed(plan, preferences.Digest), ReminderNotice.ZoneOf(user), now);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);
}

/// <summary>Payload of <c>digest.build</c>.</summary>
public sealed record BuildDigestJob(Guid UserId)
{
    public const string Type = "digest.build";
}

internal sealed class BuildDigestJobHandler(DigestService digests) : JobHandler<BuildDigestJob>
{
    public override string Type => BuildDigestJob.Type;

    protected override Task HandleAsync(BuildDigestJob payload, JobContext context, CancellationToken cancellationToken) =>
        digests.BuildAsync(payload.UserId, cancellationToken);
}
