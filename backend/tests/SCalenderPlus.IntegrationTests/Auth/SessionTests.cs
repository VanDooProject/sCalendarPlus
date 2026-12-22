using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Infrastructure.Identity;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Auth;

/// <summary>Issue #8: listing and revoking sessions; a revoked session's cookie is refused right away.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class SessionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Sessions = "/api/v1/auth/sessions";

    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.AddSingleton<IClock>(_clock));

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Every_sign_in_is_listed_with_its_browser()
    {
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        using var phone = await SignInAsync(email, "Phone/1.0");
        _clock.Advance(Duration.FromMinutes(1));
        using var laptop = await SignInAsync(email, "Laptop/2.0");

        var items = await ListAsync(laptop);

        Assert.Equal(["Laptop/2.0", "Phone/1.0"], items.Select(i => (string?)i["userAgent"]));
        Assert.Equal([true, false], items.Select(i => (bool)i["current"]!));
    }

    [Fact]
    public async Task A_revoked_session_is_401_with_its_next_request()
    {
        var email = ApiTestHost.UniqueEmail();
        var userId = await _host.CreateUserAsync(email);
        using var phone = await SignInAsync(email);
        using var laptop = await SignInAsync(email);
        var other = (await ListAsync(laptop)).Single(i => !(bool)i["current"]!);

        using (var revoke = await laptop.DeleteAsync(Relative($"{Sessions}/{other["id"]}"), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }

        using (var refused = await phone.GetAsync(Relative("/api/v1/me"), Ct))
        {
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Unauthorized, ErrorCodes.Unauthenticated);
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(laptop));
        Assert.Single(await ListAsync(laptop));
        Assert.Contains("user.sessions_revoked", (await _host.AuditEventsAsync(userId)).Select(e => e.Action));
    }

    [Fact]
    public async Task Sessions_of_other_users_do_not_exist_for_me()
    {
        var mia = ApiTestHost.UniqueEmail();
        var adam = ApiTestHost.UniqueEmail("adam");
        await _host.CreateUserAsync(mia);
        await _host.CreateUserAsync(adam);
        using var miaClient = await SignInAsync(mia);
        using var adamClient = await SignInAsync(adam);
        var id = Assert.Single(await ListAsync(miaClient))["id"];

        using var response = await adamClient.DeleteAsync(Relative($"{Sessions}/{id}"), Ct);

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(miaClient));
    }

    [Fact]
    public async Task Revoking_the_others_keeps_only_the_current_session()
    {
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        using var first = await SignInAsync(email);
        using var second = await SignInAsync(email);
        using var current = await SignInAsync(email);

        using (var response = await current.PostAsync(Relative(Sessions + "/revoke-others"), null, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(first));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(second));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(current));
    }

    [Fact]
    public async Task A_copied_cookie_is_worthless_after_logout()
    {
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        using var client = _host.CreateClient();
        string cookie;
        using (var login = await ApiTestHost.LoginAsync(client, email))
        {
            cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-scal=", StringComparison.Ordinal)).Split(';')[0];
        }

        using (var logout = await client.PostAsync(Relative("/api/v1/auth/logout"), null, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        using var thief = _host.Api.CreateClient(new() { BaseAddress = ApiTestHost.BaseAddress, HandleCookies = false });
        thief.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(thief));
    }

    [Fact]
    public async Task Changing_the_second_factor_ends_other_sessions_at_once_and_keeps_the_current_one()
    {
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        using var other = await SignInAsync(email);
        using var current = await SignInAsync(email);
        var id = CurrentId(await ListAsync(current));

        using (var setup = await current.PostAsync(Relative("/api/v1/me/two-factor/setup"), null, Ct))
        {
            var secret = (string)JsonNode.Parse(await setup.Content.ReadAsStringAsync(Ct))!["sharedKey"]!;
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(other));

            using var enable = await current.PostAsJsonAsync("/api/v1/me/two-factor/enable", new { code = Totp.Compute(secret), password = ApiTestHost.Password }, Ct);
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }

        // Re-issuing the cookie does not start another session.
        Assert.Equal(id, CurrentId(await ListAsync(current)));
        Assert.Single(await ListAsync(current));
    }

    [Fact]
    public async Task A_session_ends_after_two_weeks_without_a_request()
    {
        var email = ApiTestHost.UniqueEmail();
        var userId = await _host.CreateUserAsync(email);
        using var idle = await SignInAsync(email);
        using var used = await SignInAsync(email);

        _clock.Advance(Duration.FromDays(10));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(used)); // recorded: counts from here
        _clock.Advance(Duration.FromDays(5));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(idle));
        Assert.Single(await ListAsync(used));

        // The next sign-in cleans up.
        using var fresh = await SignInAsync(email);
        Assert.Equal(2, await _host.QueryAsync(db => db.UserSessions.CountAsync(s => s.UserId == userId, Ct)));
    }

    private static string? CurrentId(IEnumerable<JsonNode> items) => (string?)items.Single(i => (bool)i["current"]!)["id"];

    private static Uri Relative(string path) => new(path, UriKind.Relative);

    private async Task<HttpClient> SignInAsync(string email, string userAgent = "Test/1.0")
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        using var response = await ApiTestHost.LoginAsync(client, email);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<IReadOnlyList<JsonNode>> ListAsync(HttpClient client) =>
        [.. JsonNode.Parse(await client.GetStringAsync(Relative(Sessions), Ct))!["items"]!.AsArray().Select(i => i!)];

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Relative("/api/v1/me"), Ct);
        return response.StatusCode;
    }
}
