using NodaTime;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Push;

/// <summary>Sends to the push service of a browser (implemented in Infrastructure).</summary>
public interface IWebPushClient
{
    /// <param name="payload">At most <see cref="WebPushCrypto.MaxPayloadLength"/> bytes; encrypted for the browser.</param>
    /// <param name="timeToLive">How long the push service keeps it for a browser that is offline.</param>
    /// <returns>False when the subscription no longer exists.</returns>
    /// <exception cref="WebPushException">The push service rejected the message.</exception>
    Task<bool> SendAsync(PushSubscription subscription, ReadOnlyMemory<byte> payload, Duration timeToLive, CancellationToken cancellationToken = default);
}

/// <summary>A push service answered with an error. The message never contains the endpoint.</summary>
public sealed class WebPushException : Exception
{
    public WebPushException()
    {
    }

    public WebPushException(string message)
        : base(message)
    {
    }

    public WebPushException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public WebPushException(int statusCode)
        : base($"The push service answered HTTP {statusCode}.") => StatusCode = statusCode;

    public int StatusCode { get; }

    /// <summary>Sending it again cannot help; 429 and 5xx can.</summary>
    public bool IsPermanent => StatusCode is >= 300 and < 500 and not 429;
}
