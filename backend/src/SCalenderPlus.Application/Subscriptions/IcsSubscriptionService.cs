using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Import;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Subscriptions;

/// <summary>A subscription with the number of live events it imported.</summary>
public sealed record IcsSubscriptionView(IcsSubscription Subscription, int EventCount);

/// <summary>A calendar's subscriptions and the shortest interval its plan allows.</summary>
public sealed record IcsSubscriptionList(IReadOnlyList<IcsSubscriptionView> Items, int MinIntervalMinutes);

/// <summary>Changed members of a subscription; null = unchanged.</summary>
public sealed record IcsSubscriptionChanges(string? Name, int? IntervalMinutes, bool? Enabled);

/// <summary>
/// Subscriptions to external calendars (ical-caldav.md §2, api.md "ICS subscriptions"): everything needs
/// <c>manage</c> on the calendar. The number per plan subject and the shortest interval are plan limits.
/// <see cref="IcsSyncService"/> does the importing.
/// </summary>
public sealed class IcsSubscriptionService(
    IAppDbContext db,
    CalendarAccessLoader access,
    AccessFence fence,
    EventQueryService queries,
    EventWriter writer,
    IcsImportService imports,
    ICalendarFetcher fetcher,
    IEntitlementService entitlements,
    IJobScheduler jobs,
    IAuditLog audit,
    IOptions<AppOptions> app,
    IOptions<OutboundOptions> outbound,
    IClock clock)
{
    public async Task<IcsSubscriptionList> ListAsync(Guid actorId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        var loaded = await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
        var items = await db.IcsSubscriptions.AsNoTracking().Where(s => s.CalendarId == calendarId).OrderBy(s => s.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var counts = await queries.SubscriptionEventCountsAsync([.. items.Select(s => s.Id)], cancellationToken).ConfigureAwait(false);
        var (_, limits) = await LimitsAsync(loaded.Calendar, cancellationToken).ConfigureAwait(false);
        return new IcsSubscriptionList([.. items.Select(s => new IcsSubscriptionView(s, counts.GetValueOrDefault(s.Id)))], limits.MinIcsSyncMinutes);
    }

    /// <summary>Fetches the URL and reports what a subscription would import now; stores nothing.</summary>
    public async Task<IcsImportResult> PreviewAsync(Guid actorId, Guid calendarId, string? url, CancellationToken cancellationToken = default)
    {
        await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
        var fetched = await fetcher.FetchAsync(ParseUrl(url), null, null, cancellationToken).ConfigureAwait(false);
        if (fetched.Content is null)
        {
            throw new AppException(
                ErrorCodes.IcsFetchFailed,
                "The calendar could not be loaded from this address.",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["reason"] = fetched.Error ?? IcsSyncErrors.HttpError });
        }

        return await imports.UploadAsync(actorId, calendarId, fetched.Content, dryRun: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Subscribes the calendar and queues the first sync. Frozen calendars and a URL the calendar already has: 409;
    /// beyond the plan's number of subscriptions: 402.
    /// </summary>
    /// <param name="intervalMinutes">Null: the plan's minimum, but at least an hour.</param>
    public async Task<IcsSubscriptionView> CreateAsync(Guid actorId, Guid calendarId, string? url, string? name, int? intervalMinutes, CancellationToken cancellationToken = default)
    {
        var parsed = ParseUrl(url);
        return await db.InTransactionAsync(async ct =>
        {
            await fence.ForWriteAsync(actorId, calendarId, ct).ConfigureAwait(false);
            var loaded = await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: ct).ConfigureAwait(false);
            if (loaded.Calendar.FrozenAt is not null)
            {
                throw CalendarErrors.Frozen();
            }

            var (subject, limits) = await LimitsAsync(loaded.Calendar, ct).ConfigureAwait(false);
            var interval = intervalMinutes ?? Math.Max(60, limits.MinIcsSyncMinutes);
            CheckInterval(interval, limits.MinIcsSyncMinutes);

            var owner = subject.BillingOwnerId;
            await db.LockAsync(owner, ct).ConfigureAwait(false); // serializes the count of the plan subject
            if (await db.IcsSubscriptions.AnyAsync(s => s.CalendarId == calendarId && s.Url == parsed.AbsoluteUri, ct).ConfigureAwait(false))
            {
                throw new AppException(ErrorCodes.Conflict, "The calendar already subscribes to this address.");
            }

            var used = await db.IcsSubscriptions.CountAsync(
                s => db.Calendars.Any(c => c.Id == s.CalendarId
                    && (c.OwnerUserId == owner || db.Groups.Any(g => g.Id == c.OwnerGroupId && g.OwnerUserId == owner))),
                ct).ConfigureAwait(false);
            await entitlements.EnsureCanAddIcsSubscriptionAsync(subject, used, ct).ConfigureAwait(false);

            var now = clock.Now();
            var subscription = new IcsSubscription
            {
                Id = Guid.CreateVersion7(),
                CalendarId = calendarId,
                CreatedBy = actorId,
                Name = string.IsNullOrWhiteSpace(name) ? Shortened(parsed.Host) : CheckName(name),
                Url = parsed.AbsoluteUri,
                IntervalMinutes = interval,
                Enabled = true,
                NextRunAt = now + Duration.FromMinutes(interval), // the first run is queued below
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.IcsSubscriptions.Add(subscription);
            audit.Record(IcsSubscriptionAuditActions.Created, CalendarAuditActions.ResourceType, calendarId.ToString(), null, State(subscription), owner);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await IcsSyncService.EnqueueAsync(jobs, subscription.Id, ct).ConfigureAwait(false);
            return new IcsSubscriptionView(subscription, 0);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Renames, reschedules, pauses or resumes. Resuming syncs at once, and by whoever resumes: they become the
    /// creator of events imported from then on.
    /// </summary>
    public Task<IcsSubscriptionView> UpdateAsync(Guid actorId, Guid subscriptionId, IcsSubscriptionChanges changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return db.InTransactionAsync(async ct =>
        {
            var (subscription, calendar) = await RequireAsync(actorId, subscriptionId, ct).ConfigureAwait(false);
            var before = State(subscription);
            var (subject, limits) = await LimitsAsync(calendar, ct).ConfigureAwait(false);
            if (changes.Name is not null)
            {
                subscription.Name = CheckName(changes.Name);
            }

            var now = clock.Now();
            if (changes.IntervalMinutes is { } interval && interval != subscription.IntervalMinutes)
            {
                CheckInterval(interval, limits.MinIcsSyncMinutes);
                subscription.IntervalMinutes = interval;
                subscription.NextRunAt = Instant.Min(subscription.NextRunAt, now + Duration.FromMinutes(interval));
            }

            var resumed = changes.Enabled is true && !subscription.Enabled;
            if (resumed)
            {
                if (calendar.FrozenAt is not null)
                {
                    throw CalendarErrors.Frozen();
                }

                subscription.CreatedBy = actorId;
                subscription.ConsecutiveFailures = 0;
                subscription.LastError = null;
                subscription.NextRunAt = now + Duration.FromMinutes(subscription.IntervalMinutes);
                subscription.ForgetContent();
            }

            subscription.Enabled = changes.Enabled ?? subscription.Enabled;
            var after = State(subscription);
            if (after != before)
            {
                subscription.UpdatedAt = now;
                audit.Record(IcsSubscriptionAuditActions.Updated, CalendarAuditActions.ResourceType, calendar.Id.ToString(), before, after, subject.BillingOwnerId);
            }

            await SaveAsync(ct).ConfigureAwait(false);
            if (resumed)
            {
                await IcsSyncService.EnqueueAsync(jobs, subscriptionId, ct).ConfigureAwait(false);
            }

            var counts = await queries.SubscriptionEventCountsAsync([subscriptionId], ct).ConfigureAwait(false);
            return new IcsSubscriptionView(subscription, counts.GetValueOrDefault(subscriptionId));
        }, cancellationToken);
    }

    /// <summary>Queues a full sync now (paused: 409). Does nothing more when one is already queued.</summary>
    public Task SyncNowAsync(Guid actorId, Guid subscriptionId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            var (subscription, _) = await RequireAsync(actorId, subscriptionId, ct).ConfigureAwait(false);
            if (!subscription.Enabled)
            {
                throw new AppException(ErrorCodes.Conflict, "The subscription is paused; resume it first.");
            }

            subscription.ForgetContent();
            await SaveAsync(ct).ConfigureAwait(false);
            return await IcsSyncService.EnqueueAsync(jobs, subscriptionId, ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>
    /// Unsubscribes. The imported events go with it unless <paramref name="keepEvents"/>; events that were edited or
    /// moved here always stay. Allowed in frozen calendars.
    /// </summary>
    public Task DeleteAsync(Guid actorId, Guid subscriptionId, bool keepEvents, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            var (subscription, calendar) = await RequireAsync(actorId, subscriptionId, ct).ConfigureAwait(false);
            await db.LockAsync(calendar.Id, ct).ConfigureAwait(false); // waits for a running sync
            if (!keepEvents)
            {
                var now = clock.Now();
                foreach (var ev in (await queries.OfSubscriptionAsync(subscriptionId, ct).ConfigureAwait(false)).Where(IcsSyncPlanner.Follows))
                {
                    ev.DeletedAt = ev.UpdatedAt = now;
                    writer.Synced(ev);
                }
            }

            db.IcsSubscriptions.Remove(subscription);
            var (subject, _) = await LimitsAsync(calendar, ct).ConfigureAwait(false);
            audit.Record(IcsSubscriptionAuditActions.Deleted, CalendarAuditActions.ResourceType, calendar.Id.ToString(), State(subscription), null, subject.BillingOwnerId);
            await SaveAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private Uri ParseUrl(string? url) => IcsUrl.Parse(url, app.Value.PublicBaseUrl, outbound.Value.AllowPrivateNetworks);

    /// <summary>For changes, inside their transaction: takes <see cref="AccessFence"/>, then loads the subscription and checks <c>manage</c>.</summary>
    private async Task<(IcsSubscription Subscription, Calendar Calendar)> RequireAsync(Guid actorId, Guid subscriptionId, CancellationToken cancellationToken)
    {
        var calendarId = await db.IcsSubscriptions.Where(s => s.Id == subscriptionId).Select(s => (Guid?)s.CalendarId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw SubscriptionNotFound();
        await fence.ForWriteAsync(actorId, calendarId, cancellationToken).ConfigureAwait(false);
        var subscription = await db.IcsSubscriptions.SingleOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken).ConfigureAwait(false)
            ?? throw SubscriptionNotFound(); // removed meanwhile
        var loaded = await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
        return (subscription, loaded.Calendar);
    }

    private async Task<(PlanSubject Subject, Core.Entitlements.PlanLimitValues Limits)> LimitsAsync(Calendar calendar, CancellationToken cancellationToken)
    {
        var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        return (subject, (await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Limits);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(ErrorCodes.Conflict, "The subscription was synced or changed meanwhile. Try again.");
        }
    }

    private static AppException SubscriptionNotFound() => new(ErrorCodes.NotFound, "Subscription not found.");

    private static string CheckName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length is > 0 and <= IcsSubscription.NameMaxLength
            ? trimmed
            : throw Validation.Failed("name", $"Use 1 to {IcsSubscription.NameMaxLength} characters.");
    }

    private static void CheckInterval(int minutes, int minimum)
    {
        if (minutes < minimum || minutes > IcsSubscription.MaxIntervalMinutes)
        {
            throw Validation.Failed("intervalMinutes", $"This calendar's plan allows {minimum} to {IcsSubscription.MaxIntervalMinutes} minutes.");
        }
    }

    private static string Shortened(string host) => host.Length <= IcsSubscription.NameMaxLength ? host : host[..IcsSubscription.NameMaxLength];

    private static SubscriptionState State(IcsSubscription s) => new(s.Id, s.Name, new Uri(s.Url).Host, s.IntervalMinutes, s.Enabled);

    private sealed record SubscriptionState(Guid SubscriptionId, string Name, string Host, int IntervalMinutes, bool Enabled);
}

/// <summary>Audit actions of subscriptions, recorded on their calendar (resource type <c>calendar</c>); the URL appears only as its host.</summary>
public static class IcsSubscriptionAuditActions
{
    public const string Created = "calendar.ics_subscription.created";
    public const string Updated = "calendar.ics_subscription.updated";
    public const string Deleted = "calendar.ics_subscription.deleted";
}
