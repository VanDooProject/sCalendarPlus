using NodaTime;

namespace SCalendarPlus.Core.Notifications;

/// <summary>A browser that receives the user's notifications (<c>push_subscriptions</c>, W3C Push API).</summary>
public sealed class PushSubscription
{
    public const int EndpointMaxLength = 2048;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>Whoever signed in last on that browser.</summary>
    public Guid UserId { get; set; }

    /// <summary>The browser's address at its vendor's push service. Whoever knows it can reach the browser: never log it.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>The browser's public key (P-256, uncompressed point).</summary>
    public byte[] P256dh { get; set; } = [];

    /// <summary>The browser's authentication secret.</summary>
    public byte[] Auth { get; set; } = [];

    public Instant CreatedAt { get; set; }
}
