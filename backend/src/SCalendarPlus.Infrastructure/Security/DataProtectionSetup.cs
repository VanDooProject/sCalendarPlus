using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Security;

internal static class DataProtectionSetup
{
    /// <summary>
    /// Shared application discriminator: the api and the worker must read each other's protected payloads
    /// (e.g. tokens issued by the api, emails rendered by the worker).
    /// </summary>
    public const string ApplicationName = "scalenderplus";

    /// <summary>
    /// Persists the Data Protection key ring in PostgreSQL (<c>data_protection_keys</c>), so cookies and
    /// protected tokens survive restarts and work across replicas of read-only containers without volumes
    /// (docs/deployment/coolify.md §4–5). With a certificate (<see cref="KeyRingCertificates"/>) the keys are encrypted.
    /// </summary>
    public static IServiceCollection AddPersistentDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        var certificates = KeyRingCertificates.Load(configuration);
        services.AddSingleton(certificates);
        services.AddScoped<KeyRingProtector>();

        var dataProtection = services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToDbContext<AppDbContext>();
        if (certificates.Current is { } current)
        {
            dataProtection
                .ProtectKeysWithCertificate(current)
                .UnprotectKeysWithAnyCertificate([current, .. certificates.Previous]);
        }

        return services;
    }
}
