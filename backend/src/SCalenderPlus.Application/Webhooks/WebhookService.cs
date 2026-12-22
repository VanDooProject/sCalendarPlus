using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Core.Webhooks;

namespace SCalenderPlus.Application.Webhooks;

/// <param name="OverLimit">Not used because the owner's plan allows fewer webhooks.</param>
public sealed record WebhookView(Webhook Webhook, bool OverLimit);

/// <param name="Max">How many the plan allows; null = unlimited.</param>
public sealed record WebhookList(IReadOnlyList<WebhookView> Items, int? Max);

/// <summary>Members of a webhook; null = unchanged (when creating: name = host of the URL, the rest is required).</summary>
public sealed record WebhookInput(string? Name, string? Url, IReadOnlyList<Guid>? CalendarIds, IReadOnlyList<string>? Events, bool? Enabled);

/// <summary>
/// A user's own webhooks (api.md §7); nobody else sees them (<c>404</c>). Watching a calendar needs any level on it;
/// what is sent depends on the level at that time (<see cref="WebhookDispatcher"/>).
/// </summary>
public sealed class WebhookService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    IEntitlementService entitlements,
    IWebhookSecretProtector secrets,
    IJobScheduler jobs,
    IAuditLog audit,
    IOptions<OutboundOptions> outbound,
    IClock clock)
{
    /// <summary>Entries of the delivery log that are returned, newest first.</summary>
    public const int MaxDeliveries = 100;

    public async Task<WebhookList> ListAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        var items = await db.Webhooks.AsNoTracking().Where(w => w.OwnerId == actorId).OrderBy(w => w.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var max = (await entitlements.GetAsync(actorId, cancellationToken).ConfigureAwait(false)).Limits.Webhooks;
        return new WebhookList([.. items.Select((w, i) => new WebhookView(w, i >= max))], max);
    }

    /// <returns>The webhook and its signing secret, which cannot be read again.</returns>
    public Task<(WebhookView Webhook, string Secret)> CreateAsync(Guid actorId, WebhookInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(actorId, ct).ConfigureAwait(false); // serializes the count
            var used = await db.Webhooks.CountAsync(w => w.OwnerId == actorId, ct).ConfigureAwait(false);
            await entitlements.EnsureCanAddWebhookAsync(actorId, used, ct).ConfigureAwait(false);

            var url = ParseUrl(input.Url);
            var secret = WebhookSignature.NewSecret();
            var now = clock.Now();
            var webhook = new Webhook
            {
                Id = Guid.CreateVersion7(),
                OwnerId = actorId,
                Name = string.IsNullOrWhiteSpace(input.Name) ? url.Host[..Math.Min(url.Host.Length, Webhook.NameMaxLength)] : CheckName(input.Name),
                Url = url.AbsoluteUri,
                CalendarIds = await CheckCalendarsAsync(actorId, input.CalendarIds, [], ct).ConfigureAwait(false),
                Events = CheckEvents(input.Events),
                ProtectedSecret = secrets.Protect(secret),
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Webhooks.Add(webhook);
            Audit(WebhookAuditActions.Created, webhook, null, State(webhook));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return (new WebhookView(webhook, OverLimit: false), secret);
        }, cancellationToken);
    }

    /// <summary>Last write wins. Switching off drops what waits to be sent; switching on starts afresh.</summary>
    public Task<WebhookView> UpdateAsync(Guid actorId, Guid webhookId, WebhookInput changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return db.InTransactionAsync(async ct =>
        {
            var webhook = await RequireAsync(actorId, webhookId, ct).ConfigureAwait(false);
            var before = State(webhook);
            var now = clock.Now();
            webhook.Name = changes.Name is null ? webhook.Name : CheckName(changes.Name);
            webhook.Url = changes.Url is null ? webhook.Url : ParseUrl(changes.Url).AbsoluteUri;
            webhook.CalendarIds = changes.CalendarIds is null
                ? webhook.CalendarIds
                : await CheckCalendarsAsync(actorId, changes.CalendarIds, webhook.CalendarIds, ct).ConfigureAwait(false);
            webhook.Events = changes.Events is null ? webhook.Events : CheckEvents(changes.Events);
            if (changes.Enabled is false && webhook.DisabledAt is null)
            {
                webhook.DisabledAt = now;
                await WebhookDispatcher.DropPendingAsync(db, webhookId, ct).ConfigureAwait(false);
            }
            else if (changes.Enabled is true && webhook.DisabledAt is not null)
            {
                webhook.DisabledAt = null;
                webhook.DisabledByFailures = false;
                webhook.FailureCount = 0;
                webhook.NextAttemptAt = null;
            }

            webhook.UpdatedAt = now;
            Audit(WebhookAuditActions.Updated, webhook, before, State(webhook));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new WebhookView(webhook, await IsOverLimitAsync(webhook, ct).ConfigureAwait(false));
        }, cancellationToken);
    }

    public async Task DeleteAsync(Guid actorId, Guid webhookId, CancellationToken cancellationToken = default)
    {
        var webhook = await RequireAsync(actorId, webhookId, cancellationToken).ConfigureAwait(false);
        db.Webhooks.Remove(webhook);
        Audit(WebhookAuditActions.Deleted, webhook, State(webhook), null);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(Guid actorId, Guid webhookId, CancellationToken cancellationToken = default)
    {
        await RequireAsync(actorId, webhookId, cancellationToken).ConfigureAwait(false);
        return await db.WebhookDeliveries.AsNoTracking().Where(d => d.WebhookId == webhookId)
            .OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id).Take(MaxDeliveries)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a <c>ping</c>, also while the webhook pauses after a failure. Switched off or over the plan: 409.</summary>
    public Task<WebhookDelivery> TestAsync(Guid actorId, Guid webhookId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            var webhook = await RequireAsync(actorId, webhookId, ct).ConfigureAwait(false);
            if (webhook.DisabledAt is not null || await IsOverLimitAsync(webhook, ct).ConfigureAwait(false))
            {
                throw new AppException(ErrorCodes.Conflict, "The webhook is off; switch it on first.");
            }

            var now = clock.Now();
            var delivery = new WebhookDelivery { Id = Guid.CreateVersion7(), WebhookId = webhookId, Type = WebhookEventTypes.Ping, OccurredAt = now, CreatedAt = now };
            db.WebhookDeliveries.Add(delivery);
            webhook.NextAttemptAt = null;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await WebhookDispatcher.EnqueueAsync(jobs, webhookId, ct).ConfigureAwait(false);
            return delivery;
        }, cancellationToken);

    private async Task<Webhook> RequireAsync(Guid actorId, Guid webhookId, CancellationToken cancellationToken) =>
        await db.Webhooks.SingleOrDefaultAsync(w => w.Id == webhookId && w.OwnerId == actorId, cancellationToken).ConfigureAwait(false)
        ?? throw new AppException(ErrorCodes.NotFound, "Webhook not found.");

    private async Task<bool> IsOverLimitAsync(Webhook webhook, CancellationToken cancellationToken) =>
        (await ListAsync(webhook.OwnerId, cancellationToken).ConfigureAwait(false)).Items.Any(w => w.OverLimit && w.Webhook.Id == webhook.Id);

    private Uri ParseUrl(string? value)
    {
        var allowPrivate = outbound.Value.AllowPrivateNetworks;
        return value?.Trim() is { Length: <= Webhook.UrlMaxLength } text
            && Uri.TryCreate(text, UriKind.Absolute, out var url)
            && IcsUrl.IsAllowed(url, allowPrivate)
            && (allowPrivate || url.Scheme == Uri.UriSchemeHttps)
            && url.AbsoluteUri.Length <= Webhook.UrlMaxLength
                ? url
                : throw Validation.Failed("url", "Use an https:// address without user name and password, on the default port.");
    }

    /// <param name="current">Already watched: they may stay even if the owner lost access or they were deleted.</param>
    private async Task<List<Guid>> CheckCalendarsAsync(Guid actorId, IReadOnlyList<Guid>? ids, IReadOnlyList<Guid> current, CancellationToken cancellationToken)
    {
        List<Guid> distinct = [.. (ids ?? []).Distinct()];
        if (distinct.Count is 0 or > Webhook.MaxCalendars)
        {
            throw Validation.Failed("calendarIds", $"Choose 1 to {Webhook.MaxCalendars} calendars.");
        }

        var added = distinct.Except(current).ToList();
        if (added.Count > 0)
        {
            var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
            var visible = await calendars.VisibleAsync(principal, added, cancellationToken).ConfigureAwait(false);
            if (visible.Count < added.Count)
            {
                throw Validation.Failed("calendarIds", "One of the calendars does not exist or is not visible to you.");
            }
        }

        return distinct;
    }

    private static List<string> CheckEvents(IReadOnlyList<string>? types)
    {
        List<string> chosen = [.. WebhookEventTypes.Subscribable.Where(t => types?.Contains(t) is true)];
        return chosen.Count > 0 && types!.All(chosen.Contains)
            ? chosen
            : throw Validation.Failed("events", $"Choose at least one of: {string.Join(", ", WebhookEventTypes.Subscribable)}.");
    }

    private static string CheckName(string name) => name.Trim() is { Length: > 0 and <= Webhook.NameMaxLength } trimmed
        ? trimmed
        : throw Validation.Failed("name", $"Use 1 to {Webhook.NameMaxLength} characters.");

    private void Audit(string action, Webhook webhook, WebhookState? before, WebhookState? after) =>
        audit.Record(action, WebhookAuditActions.ResourceType, webhook.Id.ToString(), before, after, webhook.OwnerId);

    private static WebhookState State(Webhook w) => new(w.Name, new Uri(w.Url).Host, [.. w.CalendarIds], [.. w.Events], w.DisabledAt is null);

    private sealed record WebhookState(string Name, string Host, IReadOnlyList<Guid> CalendarIds, IReadOnlyList<string> Events, bool Enabled);
}

/// <summary>Audit actions of webhooks; the URL appears only as its host, the secret never.</summary>
public static class WebhookAuditActions
{
    public const string ResourceType = "webhook";

    public const string Created = "webhook.created";
    public const string Updated = "webhook.updated";
    public const string Deleted = "webhook.deleted";

    /// <summary>Switched off by the app after too many failures.</summary>
    public const string Disabled = "webhook.disabled";
}
