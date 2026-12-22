using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Webhooks;

namespace SCalendarPlus.Application.Webhooks;

/// <summary>
/// The worker's side of webhooks (api.md §7). <see cref="FanOutAsync"/> turns changes into deliveries for the webhooks
/// whose owner may see them, <see cref="DeliverAsync"/> sends them one after the other, checking access again.
/// At least once and without a guaranteed order: receivers go by the delivery id and <c>occurredAt</c>.
/// </summary>
public sealed class WebhookDispatcher(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    EventQueryService events,
    IEntitlementService entitlements,
    IUserDirectory users,
    IWebhookSender sender,
    IWebhookSecretProtector secrets,
    IJobScheduler jobs,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>A job ends after this long and leaves the rest to the next one, so other jobs get their turn.</summary>
    private static readonly Duration _maxRun = Duration.FromSeconds(30);

    public async Task FanOutAsync(WebhookFanOutJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        var calendarIds = job.Changes.Select(c => c.CalendarId).Distinct().ToList();
        var webhooks = await db.Webhooks.AsNoTracking()
            .Where(w => w.DisabledAt == null && w.CalendarIds.Any(id => calendarIds.Contains(id)))
            .OrderBy(w => w.Id).ToListAsync(cancellationToken).ConfigureAwait(false);

        await db.InTransactionAsync(async ct =>
        {
            var now = clock.Now();
            var due = new List<Guid>();
            foreach (var webhook in webhooks)
            {
                if (!await IsActiveAsync(webhook, ct).ConfigureAwait(false))
                {
                    continue;
                }

                var added = false;
                foreach (var change in Relevant(webhook, job.Changes))
                {
                    if (await TypeAsync(webhook, change, ct).ConfigureAwait(false) is { } type && webhook.Events.Contains(type))
                    {
                        db.WebhookDeliveries.Add(new WebhookDelivery
                        {
                            Id = Guid.CreateVersion7(),
                            WebhookId = webhook.Id,
                            Type = type,
                            CalendarId = change.CalendarId,
                            EventId = change.EventId,
                            OccurredAt = Instant.FromDateTimeOffset(job.OccurredAt),
                            CreatedAt = now,
                        });
                        added = true;
                    }
                }

                if (added && (webhook.NextAttemptAt is not { } next || next <= now))
                {
                    due.Add(webhook.Id);
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            foreach (var id in due)
            {
                await EnqueueAsync(jobs, id, ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a job for every webhook with something to send, and trims the log.</summary>
    /// <returns>How many webhooks were due.</returns>
    public async Task<int> EnqueueDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var trimBefore = now - WebhookDelivery.KeepFor;
        await db.WebhookDeliveries.Where(d => d.CreatedAt < trimBefore).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var due = await db.Webhooks.AsNoTracking()
            .Where(w => w.DisabledAt == null
                && (w.NextAttemptAt == null || w.NextAttemptAt <= now)
                && db.WebhookDeliveries.Any(d => d.WebhookId == w.Id && d.Status == WebhookDeliveryStatus.Pending))
            .Select(w => w.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in due)
        {
            await EnqueueAsync(jobs, id, cancellationToken).ConfigureAwait(false);
        }

        return due.Count;
    }

    /// <summary>
    /// Sends the waiting messages of a webhook until none is left, one fails (the webhook then pauses,
    /// <see cref="Webhook.Backoff"/>) or the time is up. New messages go before failed ones, so a message the endpoint
    /// rejects does not hold up the others.
    /// </summary>
    public async Task DeliverAsync(Guid webhookId, CancellationToken cancellationToken = default)
    {
        var until = clock.Now() + _maxRun;
        while (clock.Now() < until)
        {
            var now = clock.Now();
            var webhook = await db.Webhooks.AsNoTracking().SingleOrDefaultAsync(w => w.Id == webhookId, cancellationToken).ConfigureAwait(false);
            if (webhook is null || webhook.NextAttemptAt > now)
            {
                return;
            }

            if (webhook.DisabledAt is not null || !await IsActiveAsync(webhook, cancellationToken).ConfigureAwait(false))
            {
                await DropPendingAsync(db, webhookId, cancellationToken).ConfigureAwait(false);
                return;
            }

            var expired = now - WebhookDelivery.RetryFor;
            await Pending(webhookId).Where(d => d.CreatedAt < expired)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, WebhookDeliveryStatus.Failed), cancellationToken).ConfigureAwait(false);
            var delivery = await Pending(webhookId).AsNoTracking().OrderBy(d => d.Attempts).ThenBy(d => d.CreatedAt).ThenBy(d => d.Id)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (delivery is null)
            {
                return;
            }

            if (await DataAsync(webhook, delivery, cancellationToken).ConfigureAwait(false) is not { } data)
            {
                // Deleted or hidden from the owner meanwhile. Not even logged: they may not learn of it.
                await db.WebhookDeliveries.Where(d => d.Id == delivery.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!await SendAsync(webhook, delivery, WebhookPayload.Create(delivery, data), cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    internal static Task<bool> EnqueueAsync(IJobScheduler jobs, Guid webhookId, CancellationToken cancellationToken) =>
        jobs.EnqueueUniqueAsync(WebhookDeliverJob.Type, new WebhookDeliverJob(webhookId), WebhookDeliverJob.DedupeKey(webhookId), new EnqueueOptions(MaxAttempts: 3), cancellationToken);

    /// <summary>What still waits will not be sent: the webhook is off.</summary>
    internal static Task<int> DropPendingAsync(IAppDbContext db, Guid webhookId, CancellationToken cancellationToken) =>
        db.WebhookDeliveries.Where(d => d.WebhookId == webhookId && d.Status == WebhookDeliveryStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, WebhookDeliveryStatus.Failed).SetProperty(d => d.Error, WebhookErrors.Disabled), cancellationToken);

    /// <summary>
    /// The changes the webhook watches, one per event. An event moved between two watched calendars is deleted in one and
    /// changed in the other: only the change counts, since the messages may arrive in any order.
    /// </summary>
    private static IEnumerable<WebhookChange> Relevant(Webhook webhook, IReadOnlyList<WebhookChange> changes) =>
        changes.Where(c => webhook.CalendarIds.Contains(c.CalendarId))
            .GroupBy(c => c.EventId ?? c.CalendarId)
            .Select(g => g.OrderBy(c => c.Kind).First());

    private IQueryable<WebhookDelivery> Pending(Guid webhookId) =>
        db.WebhookDeliveries.Where(d => d.WebhookId == webhookId && d.Status == WebhookDeliveryStatus.Pending);

    /// <summary>
    /// The type of message the owner gets, or null for none. An event they cannot see (any more) is <c>event.deleted</c>
    /// if they were told of it before; otherwise they get nothing, as even its id would reveal that it exists.
    /// </summary>
    private async Task<string?> TypeAsync(Webhook webhook, WebhookChange change, CancellationToken cancellationToken)
    {
        if (change.EventId is not { } eventId)
        {
            return await CalendarAsync(webhook, change.CalendarId, cancellationToken).ConfigureAwait(false) is null ? null : WebhookEventTypes.CalendarUpdated;
        }

        var found = await events.FindIncludingGoneAsync(webhook.OwnerId, eventId, change.CalendarId, cancellationToken).ConfigureAwait(false);
        if (found is { Gone: false })
        {
            return change.Kind == WebhookChangeKind.Created ? WebhookEventTypes.EventCreated : WebhookEventTypes.EventUpdated;
        }

        if (found is not null && change.Kind == WebhookChangeKind.Deleted)
        {
            return WebhookEventTypes.EventDeleted;
        }

        var last = await db.WebhookDeliveries.AsNoTracking()
            .Where(d => d.WebhookId == webhook.Id && d.EventId == eventId)
            .OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id)
            .Select(d => d.Type).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return last is null or WebhookEventTypes.EventDeleted ? null : WebhookEventTypes.EventDeleted;
    }

    /// <summary>The <c>data</c> of the message as the owner may see it now; null: nothing to send any more.</summary>
    private async Task<object?> DataAsync(Webhook webhook, WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        calendars.Reset(); // memberships may have changed since the last message
        switch (delivery.Type)
        {
            case WebhookEventTypes.Ping:
                return new { WebhookId = webhook.Id };
            case WebhookEventTypes.EventDeleted:
                return WebhookPayload.Deleted(delivery.EventId!.Value, delivery.CalendarId!.Value);
            case WebhookEventTypes.CalendarUpdated:
                return await CalendarAsync(webhook, delivery.CalendarId!.Value, cancellationToken).ConfigureAwait(false);
            default:
                return await events.FindIncludingGoneAsync(webhook.OwnerId, delivery.EventId!.Value, delivery.CalendarId!.Value, cancellationToken).ConfigureAwait(false) is { Gone: false, View: var view }
                    ? WebhookPayload.Event(view)
                    : null;
        }
    }

    private async Task<object?> CalendarAsync(Webhook webhook, Guid calendarId, CancellationToken cancellationToken)
    {
        var principal = await calendars.PrincipalAsync(webhook.OwnerId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, [calendarId], cancellationToken).ConfigureAwait(false);
        return visible.Count == 0 ? null : WebhookPayload.Calendar(visible[0].Calendar, visible[0].Level);
    }

    /// <summary>Not for owners who are suspended or being deleted. After a downgrade the oldest webhooks keep working, up to the plan's number.</summary>
    private async Task<bool> IsActiveAsync(Webhook webhook, CancellationToken cancellationToken)
    {
        if ((await users.GetAsync([webhook.OwnerId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(webhook.OwnerId) is not { Inactive: false })
        {
            return false;
        }

        var max = (await entitlements.GetAsync(webhook.OwnerId, cancellationToken).ConfigureAwait(false)).Limits.Webhooks;
        return max is null
            || (max > 0 && await db.Webhooks.CountAsync(w => w.OwnerId == webhook.OwnerId && w.Id < webhook.Id, cancellationToken).ConfigureAwait(false) < max);
    }

    /// <returns>Whether the endpoint accepted the message.</returns>
    private async Task<bool> SendAsync(Webhook webhook, WebhookDelivery delivery, string body, CancellationToken cancellationToken)
    {
        WebhookSendResult result;
        if (secrets.Unprotect(webhook.ProtectedSecret) is { } secret)
        {
            var request = new WebhookRequest(new Uri(webhook.Url), delivery.Id, delivery.Type, WebhookSignature.Create(secret, clock.GetCurrentInstant(), body), body);
            result = await sender.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            result = new WebhookSendResult(null, WebhookErrors.SecretUnreadable);
        }

        var now = clock.Now();
        var succeeded = result.Error is null;
        var status = succeeded ? WebhookDeliveryStatus.Succeeded : WebhookDeliveryStatus.Pending;
        await db.InTransactionAsync(async ct =>
        {
            await db.WebhookDeliveries.Where(d => d.Id == delivery.Id).ExecuteUpdateAsync(
                s => s.SetProperty(d => d.Status, status)
                    .SetProperty(d => d.Attempts, d => d.Attempts + 1)
                    .SetProperty(d => d.LastAttemptAt, now)
                    .SetProperty(d => d.ResponseCode, result.ResponseCode)
                    .SetProperty(d => d.Error, result.Error),
                ct).ConfigureAwait(false);
            var failures = succeeded ? 0 : webhook.FailureCount + 1;
            Instant? next = succeeded ? null : now + Webhook.Backoff(failures);
            await db.Webhooks.Where(w => w.Id == webhook.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.FailureCount, failures).SetProperty(w => w.NextAttemptAt, next), ct).ConfigureAwait(false);
            if (failures >= Webhook.FailuresToDisable || result.Error == WebhookErrors.SecretUnreadable)
            {
                await db.Webhooks.Where(w => w.Id == webhook.Id && w.DisabledAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.DisabledAt, now).SetProperty(w => w.DisabledByFailures, true), ct).ConfigureAwait(false);
                await DropPendingAsync(db, webhook.Id, ct).ConfigureAwait(false);
                audit.Record(WebhookAuditActions.Disabled, WebhookAuditActions.ResourceType, webhook.Id.ToString(), null, new { FailureCount = failures, result.Error }, webhook.OwnerId);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
        return succeeded;
    }
}
