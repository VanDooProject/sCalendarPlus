using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Api.Auth;

/// <summary>Who signed in at Google or Microsoft, read from the ID token's claims.</summary>
/// <param name="Subject">The provider's id of the account; the only thing that identifies it (emails change hands).</param>
/// <param name="Email">The address the provider states; null when it states none that is usable.</param>
/// <param name="EmailProven">
/// The provider vouches that the account controls this mailbox today. Otherwise it is only a claim, which anyone with
/// an own tenant can set, and must be confirmed by email.
/// </param>
internal sealed record ExternalIdentity(string Provider, string Subject, string? Email, bool EmailProven, string DisplayName)
{
    public static ExternalIdentity From(ExternalLoginInfo info)
    {
        var claims = info.Principal;
        var stated = Usable(claims.FindFirstValue("email"));
        var proven = stated is not null && (info.LoginProvider switch
        {
            // Google is authoritative for Gmail and for Workspace domains (hd), not for other addresses it once verified:
            // https://developers.google.com/identity/gsi/web/guides/verify-google-id-token
            ExternalLoginSetup.Google => IsTrue(claims, "email_verified")
                && (stated.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(claims.FindFirstValue("hd"))),

            // Optional claim "email domain owner verified":
            // https://learn.microsoft.com/en-us/entra/identity-platform/optional-claims-reference
            ExternalLoginSetup.Microsoft => IsTrue(claims, "xms_edov"),
            _ => false,
        });

        // Work accounts without a mailbox attribute still have a user name in the form of an address.
        var email = stated ?? Usable(claims.FindFirstValue("preferred_username"));
        var name = claims.FindFirstValue("name")?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = email?.Split('@')[0] ?? string.Empty;
        }

        return new ExternalIdentity(
            info.LoginProvider,
            info.ProviderKey,
            email,
            proven,
            name.Length > AppUser.DisplayNameMaxLength ? name[..AppUser.DisplayNameMaxLength] : name);
    }

    private static string? Usable(string? email)
    {
        email = email?.Trim();
        return email is { Length: > 0 and <= AppUser.EmailMaxLength } && new EmailAddressAttribute().IsValid(email) ? email : null;
    }

    private static bool IsTrue(ClaimsPrincipal claims, string type) =>
        claims.FindFirstValue(type) is { } value && (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
}
