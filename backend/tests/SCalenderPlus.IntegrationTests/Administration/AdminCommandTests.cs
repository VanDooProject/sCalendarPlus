using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Infrastructure;

namespace SCalenderPlus.IntegrationTests.Administration;

/// <summary><c>admin grant|revoke &lt;email&gt;</c> in a process of its own, as an operator runs it on the server.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class AdminCommandTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Grants_and_revokes_the_role_and_audits_it()
    {
        string? connectionString = null;
        await using var host = await ApiTestHost.StartAsync(postgres, settings => connectionString = settings["ConnectionStrings:Default"]);
        var email = ApiTestHost.UniqueEmail("ada");
        var id = await host.CreateUserAsync(email);

        var granted = await RunAsync(connectionString!, "grant", email.ToUpperInvariant());
        Assert.True(granted.ExitCode == 0, granted.Output);
        Assert.True((await host.FindUserAsync(email)).IsAdmin);
        Assert.Contains("two-factor", granted.Output, StringComparison.Ordinal);

        var revoked = await RunAsync(connectionString!, "revoke", email);
        Assert.True(revoked.ExitCode == 0, revoked.Output);
        Assert.False((await host.FindUserAsync(email)).IsAdmin);
        Assert.Equal(["user.admin_granted", "user.admin_revoked"], (await host.AuditEventsAsync(id)).Select(a => a.Action).Where(a => a.StartsWith("user.admin", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

        var unknown = await RunAsync(connectionString!, "grant", "nobody@example.test");
        Assert.NotEqual(0, unknown.ExitCode);
        var usage = await RunAsync(connectionString!, "promote", email);
        Assert.NotEqual(0, usage.ExitCode);
        Assert.Contains("Usage", usage.Output, StringComparison.Ordinal);
    }

    private static Task<ProcessResult> RunAsync(string connectionString, params string[] args) =>
        BackendProcess.RunAsync(
            BackendProcess.Api,
            ["admin", .. args],
            new Dictionary<string, string?> { ["ConnectionStrings__Default"] = connectionString },
            TimeSpan.FromSeconds(60));
}
