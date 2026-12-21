using System.Net;
using System.Net.Http.Json;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Auth;

/// <summary>
/// <c>Email:Enabled=false</c> (demo/test instances without SMTP): nothing is queued, accounts need no confirmation,
/// invites are links only and password reset by email answers <c>409 email_disabled</c>.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EmailDisabledTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await ApiTestHost.StartAsync(postgres, settings => settings["Email:Enabled"] = "false");

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Sign_up_sends_nothing_and_the_unconfirmed_account_can_invite_by_link_and_join()
    {
        var olga = await RegisterAsync("olga");
        var nora = await RegisterAsync("nora");
        using var owner = await _host.SignedInClientAsync(olga);
        using var member = await _host.SignedInClientAsync(nora);

        Assert.Empty(await _host.EmailsToAsync(olga));
        Assert.False((await _host.FindUserAsync(olga)).EmailConfirmed); // not written: switching email on asks to confirm

        var groupId = await owner.CreateGroupAsync("FC Lions");
        using var created = await owner.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { role = "member" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var url = (string)(await created.JsonAsync())["url"]!;
        var token = Uri.UnescapeDataString(url[(url.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..]);

        using var accepted = await member.SendJsonAsync(HttpMethod.Post, "/api/v1/invites/accept", new { token });

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.NotNull(await _host.RoleOfAsync(groupId, (await _host.FindUserAsync(nora)).Id));
    }

    [Fact]
    public async Task Email_invites_are_409_email_disabled()
    {
        var olga = await RegisterAsync("olga");
        using var owner = await _host.SignedInClientAsync(olga);
        var groupId = await owner.CreateGroupAsync("FC Lions");
        var invited = ApiTestHost.UniqueEmail("nora");

        using var response = await owner.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{groupId}/invites", new { email = invited, role = "member" });

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Conflict, ErrorCodes.EmailDisabled);
        Assert.Empty(await _host.EmailsToAsync(invited));
    }

    [Fact]
    public async Task Forgot_password_is_409_email_disabled_for_known_and_unknown_addresses()
    {
        var known = await RegisterAsync("mia");
        using var client = _host.CreateClient();

        foreach (var email in new[] { known, ApiTestHost.UniqueEmail("nobody") })
        {
            using var response = await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email }, Ct);
            await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Conflict, ErrorCodes.EmailDisabled);
        }

        Assert.Empty(await _host.EmailsToAsync(known));
    }

    private async Task<string> RegisterAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        using var anonymous = _host.CreateClient();
        using var registered = await anonymous.SendJsonAsync(HttpMethod.Post, "/api/v1/auth/register", new { email, password = ApiTestHost.Password, displayName = name });
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        return email;
    }
}
