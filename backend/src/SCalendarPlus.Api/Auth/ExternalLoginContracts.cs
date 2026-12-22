using System.ComponentModel.DataAnnotations;
using SCalendarPlus.Application.Accounts;

namespace SCalendarPlus.Api.Auth;

/// <param name="Providers">Configured on this instance: <c>google</c>, <c>microsoft</c>; empty on most self-hosted ones.</param>
public sealed record ExternalLoginProvidersResponse(IReadOnlyList<string> Providers);

public class CompleteExternalLoginRequest
{
    /// <summary>Same meaning as in the password login (persistent cookie).</summary>
    public bool RememberMe { get; init; }

    /// <summary>For a new account: <c>en</c> (default) or <c>de</c>.</summary>
    public string? Locale { get; init; }

    /// <summary>For a new account: IANA time zone id (default <c>UTC</c>).</summary>
    public string? TimeZone { get; init; }

    /// <summary>For a new account: version of the consent text the user agreed to; needed when the instance asks for one.</summary>
    [MaxLength(SignUpOptions.ConsentVersionMaxLength)]
    public string? ConsentVersion { get; init; }
}

public sealed class ConfirmExternalLoginRequest : CompleteExternalLoginRequest
{
    /// <summary>The <c>token</c> query value of the link in the email.</summary>
    [Required]
    [MaxLength(4096)]
    public string Token { get; init; } = string.Empty;
}

/// <param name="TwoFactorRequired">Complete the login with <c>POST /api/v1/auth/login/2fa</c>, as after a password.</param>
/// <param name="ConfirmationSentTo">
/// Set when the address has to be confirmed first: a link was sent there, to be opened in this browser within an hour.
/// Says nothing about whether the address has an account.
/// </param>
/// <param name="User">The signed-in user (session cookie set), otherwise null.</param>
public sealed record ExternalLoginResponse(bool TwoFactorRequired, string? ConfirmationSentTo, MeResponse? User);

/// <param name="Provider"><c>google</c> or <c>microsoft</c>.</param>
/// <param name="Email">The address of the account at the provider when it was linked; it can differ from the user's.</param>
public sealed record LinkedLoginResponse(string Provider, string? Email);

public sealed record LinkedLoginListResponse(IReadOnlyList<LinkedLoginResponse> Items);
