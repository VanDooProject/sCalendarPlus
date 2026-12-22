using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Security;

/// <summary>
/// Data Protection encrypts only keys it creates. This brings the keys already stored under the current certificate:
/// those in clear text and those encrypted with a previous certificate. Payloads protected with them stay readable.
/// Runs after the migrations; idempotent.
/// </summary>
internal sealed partial class KeyRingProtector(
    AppDbContext db,
    KeyRingCertificates certificates,
    IServiceProvider services,
    ILoggerFactory loggerFactory)
{
    private const string EncryptedSecret = "encryptedSecret";

    private static readonly XNamespace _dataProtection = "http://schemas.asp.net/2015/03/dataProtection";
    private static readonly XNamespace _xmlSignature = "http://www.w3.org/2000/09/xmldsig#";

    /// <exception cref="InvalidOperationException">
    /// Stored keys cannot be read with the configured certificates. Starting anyway would sign everyone out.
    /// </exception>
    public async Task ProtectAsync(CancellationToken cancellationToken = default)
    {
        var changed = 0;
        foreach (var row in await db.DataProtectionKeys.ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            if (row.Xml is not null && Protect(XElement.Parse(row.Xml)) is { } protectedKey)
            {
                row.Xml = protectedKey.ToString(SaveOptions.DisableFormatting);
                changed++;
            }
        }

        if (changed > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var logger = loggerFactory.CreateLogger<KeyRingProtector>();
            LogProtected(logger, changed);
        }
    }

    /// <summary>The key under the current certificate, or null if nothing has to change.</summary>
    private XElement? Protect(XElement key)
    {
        var encrypted = key.Descendants(_dataProtection + EncryptedSecret).ToList();
        if (certificates.Current is not { } current)
        {
            return encrypted.Count == 0
                ? null
                : throw new InvalidOperationException(
                    $"The key ring is encrypted, but {KeyRingCertificates.CurrentKey} is not set (docs/deployment/coolify.md §4).");
        }

        var currentCertificate = Convert.ToBase64String(current.RawData);
        var changed = false;
        foreach (var secret in encrypted.Where(s => !IsEncryptedWith(s, currentCertificate)))
        {
            secret.ReplaceWith(Decrypt(secret));
            changed = true;
        }

        var requiresEncryption = _dataProtection + "requiresEncryption";
        var encryptor = new CertificateXmlEncryptor(current, loggerFactory);
        foreach (var secret in key.Descendants().Where(e => (bool?)e.Attribute(requiresEncryption) == true).ToList())
        {
            var info = encryptor.Encrypt(new XElement(secret));
            secret.ReplaceWith(new XElement(
                _dataProtection + EncryptedSecret,
                new XAttribute("decryptorType", info.DecryptorType.AssemblyQualifiedName!),
                info.EncryptedElement));
            changed = true;
        }

        return changed ? key : null;
    }

    private static bool IsEncryptedWith(XElement secret, string certificate) =>
        secret.Descendants(_xmlSignature + "X509Certificate")
            .Any(c => string.Concat(c.Value.Where(ch => !char.IsWhiteSpace(ch))) == certificate);

    private XElement Decrypt(XElement secret)
    {
        try
        {
            return new EncryptedXmlDecryptor(services).Decrypt(secret.Elements().Single());
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new InvalidOperationException(
                $"A stored key was encrypted with a certificate that is neither {KeyRingCertificates.CurrentKey} nor in "
                + $"{KeyRingCertificates.PreviousKey} (docs/deployment/coolify.md §4).",
                ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Encrypted {Count} stored key(s) with the current certificate")]
    private static partial void LogProtected(ILogger logger, int count);
}
