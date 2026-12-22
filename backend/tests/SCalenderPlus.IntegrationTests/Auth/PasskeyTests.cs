using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Auth;

/// <summary>Issue #8: adding passkeys and signing in with them.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class PasskeyTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Passkeys = "/api/v1/me/passkeys";

    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await ApiTestHost.StartAsync(postgres);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_passkey_signs_in_without_email_or_password()
    {
        var (email, userId, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();

        var added = await AddPasskeyAsync(client, authenticator, "Laptop");
        Assert.Equal(authenticator.CredentialId, (string?)added["id"]);
        var item = Assert.Single(JsonNode.Parse(await client.GetStringAsync(Relative(Passkeys), Ct))!["items"]!.AsArray());
        Assert.Equal("Laptop", (string?)item!["name"]);

        using var other = _host.CreateClient();
        using (var login = await LoginAsync(other, authenticator))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            Assert.Equal(email, (string?)JsonNode.Parse(await login.Content.ReadAsStringAsync(Ct))!["user"]!["email"]);
        }

        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
        Assert.Equal(["user.login_succeeded", "user.passkey_added", "user.login_succeeded"], (await _host.AuditEventsAsync(userId)).Select(e => e.Action));
        client.Dispose();
    }

    [Fact]
    public async Task A_passkey_replaces_the_second_factor()
    {
        var (email, _, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();
        await AddPasskeyAsync(client, authenticator);
        using (var setup = await client.PostAsync(Relative("/api/v1/me/two-factor/setup"), null, Ct))
        {
            var secret = (string)JsonNode.Parse(await setup.Content.ReadAsStringAsync(Ct))!["sharedKey"]!;
            using var enable = await client.PostAsJsonAsync("/api/v1/me/two-factor/enable", new { code = Totp.Compute(secret), password = ApiTestHost.Password }, Ct);
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }

        using (var password = await ApiTestHost.LoginAsync(_host.CreateClient(), email))
        {
            Assert.True((bool)JsonNode.Parse(await password.Content.ReadAsStringAsync(Ct))!["twoFactorRequired"]!);
        }

        using var login = await LoginAsync(_host.CreateClient(), authenticator);
        Assert.False((bool)JsonNode.Parse(await login.Content.ReadAsStringAsync(Ct))!["twoFactorRequired"]!);
        client.Dispose();
    }

    [Fact]
    public async Task A_suspended_account_is_refused()
    {
        var (_, userId, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();
        await AddPasskeyAsync(client, authenticator);
        await _host.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE users SET suspended_at = now() WHERE id = {userId}", Ct));

        using var other = _host.CreateClient();
        using var login = await LoginAsync(other, authenticator);

        await ProblemResponse.AssertProblemAsync(login, HttpStatusCode.Forbidden, ErrorCodes.AccountSuspended);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
        client.Dispose();
    }

    [Fact]
    public async Task A_passkey_still_works_while_the_password_is_locked_out()
    {
        var (email, _, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();
        await AddPasskeyAsync(client, authenticator);
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await ApiTestHost.LoginAsync(_host.CreateClient(), email, "wrong password 123");
        }

        using var login = await LoginAsync(_host.CreateClient(), authenticator);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.Dispose();
    }

    [Theory]
    [InlineData("https://evil.example.test", true)]
    [InlineData("https://app.example.test", false)]
    public async Task A_foreign_origin_or_an_unverified_user_is_refused(string origin, bool verifiesUser)
    {
        var (_, _, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator(origin) { VerifiesUser = verifiesUser };
        var options = await CreationOptionsAsync(client);

        using var response = await client.PostAsJsonAsync(Passkeys, new { credential = authenticator.Create(options), name = "Key" }, Ct);

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        client.Dispose();
    }

    [Fact]
    public async Task A_login_challenge_works_once_and_only_in_its_browser()
    {
        var (_, _, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();
        await AddPasskeyAsync(client, authenticator);
        using var browser = _host.CreateClient();
        var credential = authenticator.Get(await LoginOptionsAsync(browser));

        using (var elsewhere = await PostLoginAsync(_host.CreateClient(), credential))
        {
            await ProblemResponse.AssertProblemAsync(elsewhere, HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        }

        using (var first = await PostLoginAsync(browser, credential))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var second = await PostLoginAsync(browser, credential);
        await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        client.Dispose();
    }

    [Fact]
    public async Task Adding_needs_the_password_so_a_stolen_session_cannot_do_it()
    {
        var (_, _, client) = await SignedInUserAsync();

        using var response = await client.PostAsJsonAsync(Passkeys + "/options", new { password = "wrong password 123" }, Ct);

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Forbidden, ErrorCodes.ReauthenticationFailed);
        client.Dispose();
    }

    [Fact]
    public async Task A_removed_passkey_no_longer_signs_in()
    {
        var (_, _, client) = await SignedInUserAsync();
        using var authenticator = new SoftwareAuthenticator();
        await AddPasskeyAsync(client, authenticator);

        using (var remove = await client.DeleteAsync(Relative($"{Passkeys}/{authenticator.CredentialId}"), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        }

        using var login = await LoginAsync(_host.CreateClient(), authenticator);
        await ProblemResponse.AssertProblemAsync(login, HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        client.Dispose();
    }

    private static Uri Relative(string path) => new(path, UriKind.Relative);

    private async Task<(string Email, Guid UserId, HttpClient Client)> SignedInUserAsync()
    {
        var email = ApiTestHost.UniqueEmail();
        var userId = await _host.CreateUserAsync(email);
        return (email, userId, await _host.SignedInClientAsync(email));
    }

    private static async Task<JsonNode> CreationOptionsAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Passkeys + "/options", new { password = ApiTestHost.Password }, Ct);
        return await JsonAsync(response, HttpStatusCode.OK, "options");
    }

    private static async Task<JsonNode> AddPasskeyAsync(HttpClient client, SoftwareAuthenticator authenticator, string name = "Key")
    {
        var credential = authenticator.Create(await CreationOptionsAsync(client));
        using var response = await client.PostAsJsonAsync(Passkeys, new { credential, name }, Ct);
        return await JsonAsync(response, HttpStatusCode.Created);
    }

    private static async Task<JsonNode> LoginOptionsAsync(HttpClient client)
    {
        using var response = await client.PostAsync(Relative("/api/v1/auth/passkeys/options"), null, Ct);
        return await JsonAsync(response, HttpStatusCode.OK, "options");
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, SoftwareAuthenticator authenticator) =>
        await PostLoginAsync(client, authenticator.Get(await LoginOptionsAsync(client)));

    private static Task<HttpResponseMessage> PostLoginAsync(HttpClient client, JsonObject credential) =>
        client.PostAsJsonAsync("/api/v1/auth/passkeys/login", new { credential }, Ct);

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected, string? member = null)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {raw}");
        var node = JsonNode.Parse(raw)!;
        return member is null ? node : node[member]!;
    }
}
