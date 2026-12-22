using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SCalenderPlus.Application.Webhooks;

namespace SCalenderPlus.Infrastructure.Webhooks;

internal sealed class WebhookSecretProtector(IDataProtectionProvider provider) : IWebhookSecretProtector
{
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
