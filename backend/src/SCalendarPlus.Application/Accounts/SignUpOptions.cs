using System.ComponentModel.DataAnnotations;

namespace SCalendarPlus.Application.Accounts;

/// <summary>Sign-up abuse protection and consent (environment variables <c>SignUp__*</c>).</summary>
public sealed class SignUpOptions
{
    public const string SectionName = "SignUp";

    /// <summary>Reject the bundled list of disposable-email providers (default <c>true</c>).</summary>
    public bool BlockDisposableEmailDomains { get; set; } = true;

    /// <summary>Additional comma-separated domains to reject (subdomains included), e.g. <c>example.org,spam.test</c>.</summary>
    public string? BlockedEmailDomains { get; set; }

    /// <summary>
    /// Version of the explicit consent text (GDPR Art. 9) every new account must agree to, exactly as the web app of this
    /// deployment sends it; empty (default) = sign-up needs no consent.
    /// </summary>
    [StringLength(ConsentVersionMaxLength, ErrorMessage = "SignUp:ConsentVersion has at most 50 characters.")]
    public string? ConsentVersion { get; set; }

    public const int ConsentVersionMaxLength = 50;

    /// <summary>Whether a sign-up that agreed to <paramref name="agreedVersion"/> (null = none) may go ahead.</summary>
    public bool ConsentSatisfiedBy(string? agreedVersion) =>
        ConsentVersion is null || string.Equals(ConsentVersion, agreedVersion, StringComparison.Ordinal);

    internal void Normalize() => ConsentVersion = string.IsNullOrWhiteSpace(ConsentVersion) ? null : ConsentVersion.Trim();
}
