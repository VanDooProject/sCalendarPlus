using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SCalendarPlus.Application.Storage;

namespace SCalendarPlus.Infrastructure.Storage;

/// <summary>AES-256-GCM with a random key per file (stored as nonce, tag, content); the shared key ring protects the key.</summary>
internal sealed class FileCipher(IDataProtectionProvider provider) : IFileCipher
{
    private const int KeyBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly IDataProtector _protector = provider.CreateProtector("file-key.v1");

    public (byte[] Encrypted, string ProtectedKey) Encrypt(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        var encrypted = new byte[NonceBytes + TagBytes + content.Length];
        var nonce = encrypted.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, content, encrypted.AsSpan(NonceBytes + TagBytes), encrypted.AsSpan(NonceBytes, TagBytes));
        return (encrypted, _protector.Protect(Convert.ToBase64String(key)));
    }

    public byte[]? Decrypt(byte[] encrypted, string protectedKey)
    {
        ArgumentNullException.ThrowIfNull(encrypted);
        if (encrypted.Length < NonceBytes + TagBytes)
        {
            return null;
        }

        try
        {
            using var aes = new AesGcm(Convert.FromBase64String(_protector.Unprotect(protectedKey)), TagBytes);
            var content = new byte[encrypted.Length - NonceBytes - TagBytes];
            aes.Decrypt(encrypted.AsSpan(0, NonceBytes), encrypted.AsSpan(NonceBytes + TagBytes), encrypted.AsSpan(NonceBytes, TagBytes), content);
            return content;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
