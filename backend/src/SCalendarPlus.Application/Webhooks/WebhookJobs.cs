using SCalendarPlus.Application.Jobs;

namespace SCalendarPlus.Application.Webhooks;

public enum WebhookChangeKind
{
    Created = 0,
    Updated = 1,
    Deleted = 2,
}

/// <param name="EventId">Null: the calendar itself changed.</param>
public sealed record WebhookChange(Guid CalendarId, Guid? EventId, WebhookChangeKind Kind);

/// <summary>The changes of one save in calendars that webhooks watch; queued in the transaction that made them.</summary>
public sealed record WebhookFanOutJob(DateTimeOffset OccurredAt, IReadOnlyList<WebhookChange> Changes)
{
    public const string Type = "webhook.fan_out";
}

/// <summary>Sends what waits for one webhook.</summary>
public sealed record WebhookDeliverJob(Guid WebhookId)
{
    public const string Type = "webhook.deliver";

    /// <summary>One queued or running job per webhook: a slow endpoint takes one worker slot at most.</summary>
    public static string DedupeKey(Guid webhookId) => $"{Type}:{webhookId}";
}

public sealed class WebhookFanOutJobHandler(WebhookDispatcher dispatcher) : JobHandler<WebhookFanOutJob>
{
    public override string Type => WebhookFanOutJob.Type;

    protected override Task HandleAsync(WebhookFanOutJob payload, JobContext context, CancellationToken cancellationToken) =>
        dispatcher.FanOutAsync(payload, cancellationToken);
}

public sealed class WebhookDeliverJobHandler(WebhookDispatcher dispatcher) : JobHandler<WebhookDeliverJob>
{
    public override string Type => WebhookDeliverJob.Type;

    protected override Task HandleAsync(WebhookDeliverJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return dispatcher.DeliverAsync(payload.WebhookId, cancellationToken);
    }
}
