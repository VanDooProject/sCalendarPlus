using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NodaTime;

namespace SCalenderPlus.Core.Webhooks;

/// <summary><c>Scal-Signature: t={unix seconds},v1={hex HMAC-SHA256(secret, t + "." + body)}</c> (docs/development/webhooks.md).</summary>
public static class WebhookSignature
{
    public const string HeaderName = "Scal-Signature";
    public const string SecretPrefix = "whsec_";

    public static string NewSecret() => SecretPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <param name="secret">The whole secret as shown to the owner, including its prefix.</param>
    public static string Create(string secret, Instant sentAt, string body)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        ArgumentNullException.ThrowIfNull(body);
        var timestamp = sentAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(timestamp + "." + body));
        return $"t={timestamp},v1={Convert.ToHexStringLower(hash)}";
    }
}
