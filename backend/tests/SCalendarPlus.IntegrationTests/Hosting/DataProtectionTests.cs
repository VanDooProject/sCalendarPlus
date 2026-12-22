using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.Webhooks;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.IntegrationTests.Infrastructure;
using ApiProgram = SCalendarPlus.Api.Program;
using WorkerProgram = SCalendarPlus.Worker.Program;

namespace SCalendarPlus.IntegrationTests.Hosting;

/// <summary>The key ring lives in PostgreSQL: shared by api and worker, and it survives restarts.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class DataProtectionTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Payload_protected_by_one_host_is_readable_by_a_restarted_api_and_the_worker()
    {
        var settings = TestSettings.For(await postgres.CreateDatabaseAsync(), autoMigrate: true);

        string protectedPayload;
        await using (var api = new HostFactory<ApiProgram>(settings))
        {
            protectedPayload = Protector(api.Services).Protect("secret payload");
        }

        await using var restarted = new HostFactory<ApiProgram>(settings);
        await using var worker = new HostFactory<WorkerProgram>(settings);

        Assert.Equal("secret payload", Protector(restarted.Services).Unprotect(protectedPayload));
        Assert.Equal("secret payload", Protector(worker.Services).Unprotect(protectedPayload));
    }

    [Fact]
    public async Task Webhook_secrets_stored_before_the_product_was_renamed_stay_readable()
    {
        await using var api = new HostFactory<ApiProgram>(TestSettings.For(await postgres.CreateDatabaseAsync(), autoMigrate: true));
        var stored = api.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("SCalenderPlus.Webhooks.Secret").Protect("whsec_1");

        Assert.Equal("whsec_1", api.Services.GetRequiredService<IWebhookSecretProtector>().Unprotect(stored));
    }

    [Fact]
    public async Task Certificate_encrypts_stored_and_new_keys_and_can_be_changed()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var (first, second) = (CreateCertificate(), CreateCertificate());

        // Before: keys in clear text.
        var payload = await ProtectAsync(Settings(connectionString));
        Assert.All(await StoredKeysAsync(connectionString), k => Assert.Contains("<masterKey", k, StringComparison.Ordinal));

        // Turning it on encrypts the existing key; the payload stays readable by api and worker.
        await AssertMigratesAsync(connectionString, first);
        var encrypted = await StoredKeysAsync(connectionString);
        Assert.NotEmpty(encrypted);
        Assert.All(encrypted, AssertEncrypted);
        await AssertReadableAsync(payload, Settings(connectionString, first));

        // A second run changes nothing.
        await AssertMigratesAsync(connectionString, first);
        Assert.Equal(encrypted, await StoredKeysAsync(connectionString));

        // After one deployment with both, the old certificate is no longer needed.
        await AssertMigratesAsync(connectionString, second, first);
        await AssertReadableAsync(payload, Settings(connectionString, second));
    }

    [Fact]
    public async Task New_keys_are_stored_encrypted()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var settings = Settings(connectionString, CreateCertificate());

        await AssertReadableAsync(await ProtectAsync(settings), settings);

        var keys = await StoredKeysAsync(connectionString);
        Assert.NotEmpty(keys);
        Assert.All(keys, AssertEncrypted);
    }

    [Fact]
    public async Task Missing_or_wrong_certificate_fails_the_deployment_and_keeps_the_keys()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await ProtectAsync(Settings(connectionString, CreateCertificate()));
        var before = await StoredKeysAsync(connectionString);

        var missing = await MigrateAsync(connectionString);
        var wrong = await MigrateAsync(connectionString, CreateCertificate());

        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("DataProtection:Certificate is not set", missing.Output, StringComparison.Ordinal);
        Assert.Equal(1, wrong.ExitCode);
        Assert.Contains("DataProtection:PreviousCertificates", wrong.Output, StringComparison.Ordinal);
        Assert.Equal(before, await StoredKeysAsync(connectionString));
    }

    [Fact]
    public async Task Invalid_certificate_is_refused_without_printing_it()
    {
        var result = await MigrateAsync(TestSettings.UnreachableDatabase, "bm90LWEtY2VydGlmaWNhdGU=");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be a Base64-encoded PFX file", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("bm90LWEtY2VydGlmaWNhdGU=", result.Output, StringComparison.Ordinal);
    }

    private static void AssertEncrypted(string key)
    {
        Assert.Contains("encryptedSecret", key, StringComparison.Ordinal);
        Assert.DoesNotContain("<masterKey", key, StringComparison.Ordinal);
    }

    private static async Task<string> ProtectAsync(Dictionary<string, string?> settings)
    {
        await using var api = new HostFactory<ApiProgram>(settings);
        return Protector(api.Services).Protect("secret payload");
    }

    private static async Task AssertReadableAsync(string payload, Dictionary<string, string?> settings)
    {
        await using var api = new HostFactory<ApiProgram>(settings);
        await using var worker = new HostFactory<WorkerProgram>(settings);
        Assert.Equal("secret payload", Protector(api.Services).Unprotect(payload));
        Assert.Equal("secret payload", Protector(worker.Services).Unprotect(payload));
    }

    private static async Task AssertMigratesAsync(string connectionString, string certificate, string? previous = null)
    {
        var result = await MigrateAsync(connectionString, certificate, previous);
        Assert.True(result.ExitCode == 0, result.Output);
    }

    private static Task<ProcessResult> MigrateAsync(string connectionString, string? certificate = null, string? previous = null) =>
        BackendProcess.RunAsync(
            BackendProcess.Api,
            ["migrate"],
            new Dictionary<string, string?>
            {
                ["ConnectionStrings__Default"] = connectionString,
                ["DataProtection__Certificate"] = certificate,
                ["DataProtection__PreviousCertificates"] = previous,
            },
            TimeSpan.FromSeconds(90));

    private static Dictionary<string, string?> Settings(string connectionString, string? certificate = null)
    {
        var settings = TestSettings.For(connectionString, autoMigrate: true);
        settings["DataProtection:Certificate"] = certificate;
        return settings;
    }

    private static async Task<List<string>> StoredKeysAsync(string connectionString)
    {
        await using var db = new AppDbContext(
            (DbContextOptions<AppDbContext>)new DbContextOptionsBuilder<AppDbContext>().UseAppDatabase(connectionString).Options);
        return await db.DataProtectionKeys.OrderBy(k => k.Id).Select(k => k.Xml!).ToListAsync(TestContext.Current.CancellationToken);
    }

    private static string CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=key-ring", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12));
    }

    private static IDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("tests");
}
