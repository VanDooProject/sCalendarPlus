using NodaTime;

namespace SCalenderPlus.Core.CalDav;

/// <summary>
/// An app password (<c>app_passwords</c>, ical-caldav.md §3.1): the per-device credential of calendar apps that
/// connect over CalDAV with HTTP Basic (account email + this secret). It works for CalDAV only — never for the web
/// app or the JSON api — so accounts with 2FA can use calendar apps without weakening their login. Random with 120
/// bits, shown once, stored as SHA-256; revoked rows stay (audit, "last used") and no longer authenticate.
/// </summary>
public sealed class AppPassword
{
    public const int NameMaxLength = 100;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>The user's label, e.g. "iPhone".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>SHA-256 of the normalized secret.</summary>
    public byte[] SecretHash { get; set; } = [];

    public Instant CreatedAt { get; set; }

    /// <summary>Last successful sign-in (written at most every 15 minutes).</summary>
    public Instant? LastUsedAt { get; set; }

    public Instant? RevokedAt { get; set; }
}
