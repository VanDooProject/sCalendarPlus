using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Import;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;
using CalendarAccess = SCalendarPlus.Application.Calendars.CalendarAccess;

namespace SCalendarPlus.Application.Subscriptions;

/// <summary>Payload of <see cref="IcsSyncJobHandler"/>.</summary>
public sealed record IcsSyncJob(Guid SubscriptionId)
{
    public const string Type = "ics.sync";

    /// <summary>One queued or running sync per subscription.</summary>
    public static string DedupeKey(Guid subscriptionId) => $"{Type}:{subscriptionId}";
}

public sealed class IcsSyncJobHandler(IcsSyncService sync) : JobHandler<IcsSyncJob>
{
    public override string Type => IcsSyncJob.Type;

    protected override Task HandleAsync(IcsSyncJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return sync.RunAsync(payload.SubscriptionId, cancellationToken);
    }
}

/// <summary>
/// One sync of a subscription (ical-caldav.md §2): fetch, compare (<see cref="IcsSyncPlanner"/>), write. The fetch runs
/// outside the transaction; the writes run under the calendar's lock with access
/// checked again behind <see cref="AccessFence"/>. External failures are
/// recorded on the subscription and slow it down (doubling, at most a day); after <see cref="FailuresToPause"/> in a
/// row and <see cref="PauseAfter"/> without success it pauses.
/// </summary>
public sealed class IcsSyncService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    AccessFence fence,
    EventQueryService queries,
    EventWriter writer,
    IEntitlementService entitlements,
    IJobScheduler jobs,
    ICalendarFetcher fetcher,
    IClock clock)
{
    /// <summary>Runs in a row an event must be missing before it is cancelled: one broken export must not empty a calendar.</summary>
    public const int MissesToCancel = 2;

    public const int FailuresToPause = 5;

    private const int DueBatch = 200;

    private static readonly Guid _scheduleLock = new("7c0c0f0e-6f0b-4b7c-9a51-3f0f5f3b8a11");

    public static readonly Duration PauseAfter = Duration.FromDays(3);

    private static readonly Duration _maxBackoff = Duration.FromDays(1);

    /// <summary>Queues a job for every due subscription (safe on several workers).</summary>
    /// <returns>How many were due.</returns>
    public Task<int> EnqueueDueAsync(CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(_scheduleLock, ct).ConfigureAwait(false);
            var now = clock.Now();
            var due = await db.IcsSubscriptions.Where(s => s.Enabled && s.NextRunAt <= now).OrderBy(s => s.NextRunAt).Take(DueBatch)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var subscription in due)
            {
                // The run sets the real next time; until then this keeps the subscription from being due again.
                subscription.NextRunAt = now + Duration.FromMinutes(subscription.IntervalMinutes);
                await EnqueueAsync(jobs, subscription.Id, ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return due.Count;
        }, cancellationToken);

    internal static Task<bool> EnqueueAsync(IJobScheduler jobs, Guid subscriptionId, CancellationToken cancellationToken) =>
        jobs.EnqueueUniqueAsync(IcsSyncJob.Type, new IcsSyncJob(subscriptionId), IcsSyncJob.DedupeKey(subscriptionId), new EnqueueOptions(MaxAttempts: 3), cancellationToken);

    public async Task RunAsync(Guid subscriptionId, CancellationToken cancellationToken = default)
    {
        var subscription = await db.IcsSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken).ConfigureAwait(false);
        if (subscription is not { Enabled: true })
        {
            return; // removed or paused meanwhile
        }

        if (await AccessAsync(subscription, cancellationToken).ConfigureAwait(false) is (_, { } denied))
        {
            await FailAsync(subscriptionId, denied, cancellationToken).ConfigureAwait(false);
            return;
        }

        var conditional = !subscription.HasMissingEvents;
        var fetched = await fetcher.FetchAsync(
            new Uri(subscription.Url),
            conditional ? subscription.HttpEtag : null,
            conditional ? subscription.HttpLastModified : null,
            cancellationToken).ConfigureAwait(false);
        if (fetched.Error is { } error)
        {
            await FailAsync(subscriptionId, error, cancellationToken).ConfigureAwait(false);
            return;
        }

        var failure = await db.InTransactionAsync(ct => ApplyAsync(subscriptionId, fetched, ct), cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            await FailAsync(subscriptionId, failure, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns>Why nothing was written, or null.</returns>
    private async Task<string?> ApplyAsync(Guid subscriptionId, CalendarFetchResult fetched, CancellationToken cancellationToken)
    {
        var target = await db.IcsSubscriptions.Where(s => s.Id == subscriptionId).Select(s => new { s.CalendarId, s.CreatedBy }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (target is null)
        {
            return null;
        }

        var id = target.CalendarId;
        await fence.ForWriteAsync(target.CreatedBy, id, cancellationToken).ConfigureAwait(false);
        await db.LockAsync(id, cancellationToken).ConfigureAwait(false); // the UID check of event creation takes the same lock
        var subscription = await db.IcsSubscriptions.SingleOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken).ConfigureAwait(false);
        if (subscription is not { Enabled: true })
        {
            return null;
        }

        if (subscription.CreatedBy != target.CreatedBy)
        {
            await fence.ForWriteAsync(subscription.CreatedBy, id, cancellationToken).ConfigureAwait(false); // resumed by someone else meanwhile
        }

        var (access, denied) = await AccessAsync(subscription, cancellationToken).ConfigureAwait(false);
        if (access is null)
        {
            return denied;
        }

        var now = clock.Now();
        if (fetched.Content is { } content)
        {
            var zone = access.Calendar.DefaultTimeZone;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(zone + "\n" + content)); // the zone places floating times
            if (subscription.HasMissingEvents || subscription.ContentHash is null || !hash.AsSpan().SequenceEqual(subscription.ContentHash))
            {
                var roots = IcsReader.Read(content, IcsImportService.MaxEvents, out var error, out _);
                if (roots is null)
                {
                    return error == IcsReadError.TooManyEvents ? IcsSyncErrors.TooManyEvents : IcsSyncErrors.NotIcs;
                }

                IcsImportPlan incoming;
                try
                {
                    incoming = IcsImportPlanner.Plan(roots, DateTimeZoneProviders.Tzdb[zone], id, subscription.CreatedBy, now);
                }
                catch (AppException ex) when (ex.Code == ErrorCodes.IcsTooComplex)
                {
                    return IcsSyncErrors.TooComplex;
                }

                var imported = await queries.OfSubscriptionAsync(subscriptionId, cancellationToken).ConfigureAwait(false);
                var taken = await queries.ExistingUidsAsync(id, [.. incoming.Items.Select(i => i.Uid)], cancellationToken).ConfigureAwait(false);
                subscription.HasMissingEvents = Write(IcsSyncPlanner.Plan(incoming, imported, taken, now), subscriptionId, now);
            }

            subscription.ContentHash = hash;
            subscription.HttpEtag = fetched.ETag;
            subscription.HttpLastModified = fetched.LastModified;
        }

        subscription.LastRunAt = subscription.LastSuccessAt = now;
        subscription.LastError = null;
        subscription.ConsecutiveFailures = 0;
        subscription.NextRunAt = now + Jittered(await IntervalAsync(access.Calendar, subscription, cancellationToken).ConfigureAwait(false));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <returns>Whether events are missing that are not cancelled yet.</returns>
    private bool Write(IcsSyncPlan plan, Guid subscriptionId, Instant now)
    {
        foreach (var ev in plan.Create)
        {
            ev.IcsSubscriptionId = subscriptionId;
            writer.Add(ev);
        }

        foreach (var ev in plan.Returned)
        {
            ev.MissedSyncs = 0;
        }

        foreach (var (existing, incoming) in plan.Update)
        {
            Update(existing, incoming, now);
        }

        foreach (var ev in plan.Cancel)
        {
            Cancel(ev, now);
        }

        var pending = false;
        foreach (var ev in plan.Missing)
        {
            if (++ev.MissedSyncs >= MissesToCancel)
            {
                Cancel(ev, now);
            }
            else
            {
                pending = true;
            }
        }

        return pending;
    }

    private void Cancel(Event ev, Instant now)
    {
        ev.Status = EventStatus.Cancelled;
        ev.Sequence++;
        ev.UpdatedAt = now;
        writer.Synced(ev);
    }

    /// <summary>Takes over everything an import sets; color, permission overrides and creator stay.</summary>
    private void Update(Event existing, Event incoming, Instant now)
    {
        var sameSchedule = IcsSyncPlanner.SameSchedule(existing, incoming);
        if (!sameSchedule || existing.Status != incoming.Status)
        {
            existing.Sequence++; // RFC 5545: significant revision
        }

        if (!sameSchedule || !IcsSyncPlanner.SameExceptions(existing, incoming))
        {
            existing.SetTimes(incoming.Times);
            existing.Rrule = incoming.Rrule;
            existing.RDates = [.. incoming.RDates];
            existing.ExDates = [.. incoming.ExDates];
            foreach (var exception in existing.Exceptions.ToList())
            {
                writer.RemoveException(existing, exception);
            }

            foreach (var exception in incoming.Exceptions.ToList())
            {
                writer.AddException(existing, exception);
            }

            existing.RefreshSeriesBounds();
        }

        existing.Title = incoming.Title;
        existing.Description = incoming.Description;
        existing.Location = incoming.Location;
        existing.Url = incoming.Url;
        existing.Status = incoming.Status;
        existing.Transparency = incoming.Transparency;
        existing.Categories = [.. incoming.Categories];
        existing.UpdatedAt = now;
        writer.Synced(existing);
    }

    /// <summary>The creator's access when they may still import into the calendar, else why not.</summary>
    private async Task<(CalendarAccess? Access, string? Denied)> AccessAsync(IcsSubscription subscription, CancellationToken cancellationToken)
    {
        try
        {
            var access = await calendars.RequireAsync(subscription.CreatedBy, subscription.CalendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
            return access.Calendar.FrozenAt is null ? (access, null) : (null, IcsSyncErrors.CalendarFrozen);
        }
        catch (AppException)
        {
            return (null, IcsSyncErrors.CreatorLostAccess);
        }
    }

    private async Task FailAsync(Guid subscriptionId, string error, CancellationToken cancellationToken)
    {
        if (await db.IcsSubscriptions.SingleOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken).ConfigureAwait(false) is not { } subscription
            || await db.Calendars.AsNoTracking().SingleOrDefaultAsync(c => c.Id == subscription.CalendarId, cancellationToken).ConfigureAwait(false) is not { } calendar)
        {
            return;
        }

        var now = clock.Now();
        var interval = await IntervalAsync(calendar, subscription, cancellationToken).ConfigureAwait(false);
        subscription.LastRunAt = now;
        subscription.LastError = error;
        if (error == IcsSyncErrors.CalendarFrozen)
        {
            subscription.NextRunAt = now + Jittered(Duration.Max(interval, _maxBackoff)); // not the source's fault: never pauses
        }
        else
        {
            subscription.ConsecutiveFailures++;
            var backoff = interval * Math.Pow(2, Math.Min(subscription.ConsecutiveFailures - 1, 10));
            subscription.NextRunAt = now + Jittered(Duration.Max(interval, Duration.Min(backoff, _maxBackoff)));
            if (error == IcsSyncErrors.CreatorLostAccess
                || (subscription.ConsecutiveFailures >= FailuresToPause && now - (subscription.LastSuccessAt ?? subscription.CreatedAt) > PauseAfter))
            {
                subscription.Enabled = false;
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The wanted interval, or the plan's minimum when that is longer (e.g. after a downgrade).</summary>
    private async Task<Duration> IntervalAsync(Calendar calendar, IcsSubscription subscription, CancellationToken cancellationToken)
    {
        var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var minimum = (await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Limits.MinIcsSyncMinutes;
        return Duration.FromMinutes(Math.Max(minimum, subscription.IntervalMinutes));
    }

    /// <summary>Up to 5 % later, so subscriptions created together do not stay in step.</summary>
    private static Duration Jittered(Duration interval) => interval + (interval * (RandomNumberGenerator.GetInt32(0, 1000) / 20_000.0));
}
