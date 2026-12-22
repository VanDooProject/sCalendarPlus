using NodaTime;

namespace SCalendarPlus.Core.Users;

/// <summary>
/// A personal access token (<c>api_tokens</c>, docs/architecture/api.md §3.3): <c>scal_pat_</c> followed by 32
/// random bytes (base64url). Only the SHA-256 hash is stored; the token is shown once. It acts as its user,
/// limited to its <see cref="Scopes"/>; it never changes after creation, only <see cref="RevokedAt"/> ends it.
/// </summary>
public sealed class ApiToken
{
    public const string TokenStart = "scal_pat_";
    /// <summary><see cref="TokenStart"/> and 32 bytes in base64url (43 characters).</summary>
    public const int TokenLength = 52;
    public const int NameMaxLength = 100;
    public const int MaxExpiryDays = 366;

    /// <summary>Length of <see cref="Prefix"/>: <see cref="TokenStart"/> and four characters to tell tokens apart.</summary>
    public const int PrefixLength = 13;

    /// <summary>Version 7: ordered by creation, which decides what a lower plan disables (the newest ones).</summary>
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The start of the token, for display.</summary>
    public string Prefix { get; set; } = string.Empty;

    public byte[] TokenHash { get; set; } = [];

    /// <summary>Values of <see cref="ApiScopes"/>.</summary>
    public IList<string> Scopes { get; set; } = [];

    public Instant CreatedAt { get; set; }

    /// <summary>Null: does not expire.</summary>
    public Instant? ExpiresAt { get; set; }

    /// <summary>Accurate to a few minutes (not written on every request).</summary>
    public Instant? LastUsedAt { get; set; }

    public Instant? RevokedAt { get; set; }
}
