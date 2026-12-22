namespace SCalenderPlus.Application.Push;

/// <summary>
/// The instance's VAPID key pair (<c>WebPush__*</c>), read by api and worker. Without it web push is off. A new pair
/// makes all existing subscriptions useless: browsers have to turn notifications on again.
/// </summary>
public sealed class WebPushOptions
{
    public const string SectionName = "WebPush";

    /// <summary>Base64url, 65 bytes. Browsers subscribe with it.</summary>
    public string? VapidPublicKey { get; set; }

    /// <summary>Base64url, 32 bytes. Secret.</summary>
    public string? VapidPrivateKey { get; set; }

    public bool Enabled => !string.IsNullOrWhiteSpace(VapidPublicKey);

    internal void Normalize()
    {
        VapidPublicKey = VapidPublicKey?.Trim();
        VapidPrivateKey = VapidPrivateKey?.Trim();
    }

    /// <summary>Both keys, matching, or none.</summary>
    internal bool IsValid() => Enabled
        ? WebPushCrypto.IsKeyPair(VapidPublicKey!, VapidPrivateKey ?? string.Empty)
        : string.IsNullOrWhiteSpace(VapidPrivateKey);
}
