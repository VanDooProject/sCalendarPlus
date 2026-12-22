using System.ComponentModel.DataAnnotations;

namespace SCalenderPlus.Application.Webhooks;

/// <summary>Sends one signed request to a webhook: public hosts only, no redirects, bounded in time.</summary>
public interface IWebhookSender
{
    Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default);
}

/// <param name="Signature">Value of the <c>Scal-Signature</c> header.</param>
public sealed record WebhookRequest(Uri Url, Guid DeliveryId, string Type, string Signature, string Body);

/// <param name="Error">Null = accepted (2xx); otherwise one of <see cref="WebhookErrors"/>.</param>
public sealed record WebhookSendResult(int? ResponseCode, string? Error);

/// <summary>Encrypts signing secrets at rest.</summary>
public interface IWebhookSecretProtector
{
    string Protect(string secret);

    /// <summary>Null when it cannot be read any more (lost encryption keys).</summary>
    string? Unprotect(string protectedSecret);
}

/// <summary>Stable codes of failed deliveries (<c>error</c>; the web app localizes them).</summary>
public static class WebhookErrors
{
    public const string Unreachable = "unreachable";
    public const string Timeout = "timeout";
    public const string BlockedAddress = "blocked_address";
    public const string HttpError = "http_error";

    /// <summary>The webhook was switched off, or is over the plan's number, before the message was sent.</summary>
    public const string Disabled = "disabled";

    public const string SecretUnreadable = "secret_unreadable";
}

/// <summary>Scheduling of webhooks (<c>Webhooks__*</c>).</summary>
public sealed class WebhookOptions
{
    public const string SectionName = "Webhooks";

    /// <summary>How often the worker looks for webhooks with messages to send again.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(15);
}
