using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SCalendarPlus.Application.Webhooks;

namespace SCalendarPlus.Infrastructure.Webhooks;

internal sealed class WebhookSecretProtector(IDataProtectionProvider provider) : IWebhookSecretProtector
{
    // Old spelling on purpose: stored secrets cannot be decrypted under another purpose.
    private readonly IDataProtector _protector = provider.CreateProtector("SCalenderPlus.Webhooks.Secret");

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
