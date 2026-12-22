using NodaTime;

namespace SCalenderPlus.Core.Webhooks;

/// <summary>
/// An endpoint of a user that is told about changes in some calendars (<c>webhooks</c>, api.md §7). What it gets is
/// decided with the permissions of <see cref="OwnerId"/> at the time of sending.
/// </summary>
public sealed class Webhook
{
    public const int NameMaxLength = 100;
    public const int UrlMaxLength = 2000;
    public const int MaxCalendars = 50;

    /// <summary>Failed attempts in a row after which the webhook is switched off (about two days with the backoff).</summary>
    public const int FailuresToDisable = 50;

    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>May contain a secret: only the owner gets it back, and it is not logged or audited beyond its host.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The calendars it watches (no FK: ids of deleted calendars stay and match nothing).</summary>
    public List<Guid> CalendarIds { get; set; } = [];

    /// <summary>The wanted types (<see cref="WebhookEventTypes.Subscribable"/>).</summary>
    public List<string> Events { get; set; } = [];

    /// <summary>The signing secret, encrypted.</summary>
    public string ProtectedSecret { get; set; } = string.Empty;

    public Instant? DisabledAt { get; set; }

    /// <summary>Switched off by the app after <see cref="FailuresToDisable"/> failures, not by its owner.</summary>
    public bool DisabledByFailures { get; set; }

    /// <summary>Failed attempts since the last success.</summary>
    public int FailureCount { get; set; }

    /// <summary>After a failure: nothing is sent before this.</summary>
    public Instant? NextAttemptAt { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>The pause after <paramref name="failures"/> failed attempts in a row: a minute, doubling, at most an hour.</summary>
    public static Duration Backoff(int failures) => Duration.FromMinutes(Math.Min(60, 1 << Math.Clamp(failures - 1, 0, 6)));
}

public enum WebhookDeliveryStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
}

/// <summary>
/// One message to a webhook and its log entry (<c>webhook_deliveries</c>). Holds no content: the body is built for each
/// attempt, from what the owner may see then.
/// </summary>
public sealed class WebhookDelivery
{
    public const int TypeMaxLength = 50;
    public const int ErrorMaxLength = 50;

    /// <summary>How long an undeliverable message is retried.</summary>
    public static readonly Duration RetryFor = Duration.FromHours(24);

    /// <summary>How long the log is kept.</summary>
    public static readonly Duration KeepFor = Duration.FromDays(30);

    public Guid Id { get; set; }

    public Guid WebhookId { get; set; }

    public string Type { get; set; } = string.Empty;

    public Guid? CalendarId { get; set; }

    public Guid? EventId { get; set; }

    /// <summary>When the change happened.</summary>
    public Instant OccurredAt { get; set; }

    public WebhookDeliveryStatus Status { get; set; }

    public int Attempts { get; set; }

    public Instant? LastAttemptAt { get; set; }

    /// <summary>HTTP status of the last attempt; null without a response.</summary>
    public int? ResponseCode { get; set; }

    /// <summary>Why the last attempt failed (stable code); null after a success.</summary>
    public string? Error { get; set; }

    public Instant CreatedAt { get; set; }
}

public static class WebhookEventTypes
{
    public const string EventCreated = "event.created";
    public const string EventUpdated = "event.updated";
    public const string EventDeleted = "event.deleted";
    public const string CalendarUpdated = "calendar.updated";

    /// <summary>Sent only by the test endpoint, whatever the webhook subscribes to.</summary>
    public const string Ping = "ping";

    public static IReadOnlyList<string> Subscribable { get; } = [EventCreated, EventUpdated, EventDeleted, CalendarUpdated];
}
