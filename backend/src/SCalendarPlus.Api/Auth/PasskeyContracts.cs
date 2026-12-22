using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace SCalendarPlus.Api.Auth;

/// <param name="Options">
/// WebAuthn options in their JSON form, for <c>PublicKeyCredential.parseCreationOptionsFromJSON()</c> (adding) or
/// <c>parseRequestOptionsFromJSON()</c> (login).
/// </param>
public sealed record PasskeyOptionsResponse(JsonElement Options);

public sealed class PasskeyLoginRequest
{
    /// <summary>The <c>toJSON()</c> of the credential from <c>navigator.credentials.get()</c>.</summary>
    [Required]
    public JsonElement Credential { get; init; }

    /// <summary>Same meaning as in the password login (persistent cookie).</summary>
    public bool RememberMe { get; init; }
}

public sealed class AddPasskeyRequest
{
    /// <summary>The <c>toJSON()</c> of the credential from <c>navigator.credentials.create()</c>.</summary>
    [Required]
    public JsonElement Credential { get; init; }

    /// <summary>A name to recognize the passkey by.</summary>
    [Required]
    [StringLength(PasskeyEndpoints.NameMaxLength)]
    public string Name { get; init; } = string.Empty;
}

/// <param name="Id">The credential id (base64url).</param>
/// <param name="Synced">Backed up by its provider (e.g. iCloud Keychain, a password manager) and usable on other devices.</param>
public sealed record PasskeyResponse(string Id, string Name, bool Synced, DateTimeOffset CreatedAt);

public sealed record PasskeyListResponse(IReadOnlyList<PasskeyResponse> Items);
