using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace SCalendarPlus.Infrastructure.Security;

/// <summary>
/// The certificates that encrypt the Data Protection key ring in the database: <c>DataProtection__Certificate</c>
/// (current) and <c>DataProtection__PreviousCertificates</c> (comma-separated, only for decrypting during a change),
/// each a Base64-encoded PFX file without a password. Without a certificate the keys are stored in clear text.
/// </summary>
internal sealed record KeyRingCertificates(X509Certificate2? Current, IReadOnlyList<X509Certificate2> Previous)
{
    public const string CurrentKey = "DataProtection:Certificate";
    public const string PreviousKey = "DataProtection:PreviousCertificates";

    /// <exception cref="OptionsValidationException">A value is not a usable certificate. The message never contains the value.</exception>
    public static KeyRingCertificates Load(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var current = configuration[CurrentKey];
        var previous = (configuration[PreviousKey] ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (string.IsNullOrWhiteSpace(current))
        {
            return previous.Length == 0
                ? new KeyRingCertificates(null, [])
                : throw Invalid(PreviousKey, $"needs {CurrentKey} as well.");
        }

        return new KeyRingCertificates(Parse(CurrentKey, current), [.. previous.Select(p => Parse(PreviousKey, p))]);
    }

    private static X509Certificate2 Parse(string key, string value)
    {
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(value), password: null);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw Invalid(key, "must be a Base64-encoded PFX file without a password.");
        }

        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is null)
        {
            certificate.Dispose();
            throw Invalid(key, "must contain an RSA private key.");
        }

        return certificate;
    }

    private static OptionsValidationException Invalid(string key, string problem) =>
        new(key, typeof(KeyRingCertificates), [$"{key} {problem}"]);
}
