using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SCalendarPlus.Application.CalDav;

namespace SCalendarPlus.Infrastructure.Security;

/// <summary><see cref="ICredentialProtector"/> with the shared key ring: the api encrypts, the worker decrypts.</summary>
internal sealed class CredentialProtector(IDataProtectionProvider provider) : ICredentialProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("caldav-connection-password.v1");

    public string Protect(string password) => _protector.Protect(password);

    public string? Unprotect(string protectedPassword)
    {
        try
        {
            return _protector.Unprotect(protectedPassword);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
