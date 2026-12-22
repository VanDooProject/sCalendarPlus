using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Auth;

/// <summary>Personal access tokens: scopes, plan limits, expiry, revocation, and what stays closed to them.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class ApiTokenTests(PostgresFixture postgres)
{
    private static readonly string[] _allScopes =
        ["account:read", "calendars:read", "calendars:write", "events:read", "events:write", "groups:read", "groups:write", "webhooks:write"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_token_acts_as_its_user_within_its_scopes()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var session = await UserAsync(host);
        var calendar = await session.CreateCalendarAsync();
        var (_, readOnly) = await CreateAsync(session, "events:read");
        var (_, writer) = await CreateAsync(session, "events:write");
        using var reader = Bearer(host, readOnly);
        using var writing = Bearer(host, writer);
        var body = new { calendarId = calendar, title = "Match", start = new { dateTime = "2026-11-02T18:00:00" }, end = new { dateTime = "2026-11-02T20:00:00" } };

        // Roadmap: a token without events:write → 403 on POST /events.
        using var refused = await reader.PostAsJsonAsync("/api/v1/events", body, Ct);
        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
        Assert.Equal("events:write", (string?)problem["requiredScope"]);

        // No CSRF header needed: there is no ambient credential.
        using var created = await writing.PostAsJsonAsync("/api/v1/events", body, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (string?)(await created.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"];
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(reader, $"/api/v1/events/{id}"));

        // Write does not include read, and other areas stay closed.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(writing, $"/api/v1/events/{id}"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(reader, "/api/v1/calendars"));
    }

    [Fact]
    public async Task Scopes_never_exceed_the_users_permissions()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var owner = await UserAsync(host);
        using var stranger = await UserAsync(host);
        var calendar = await owner.CreateCalendarAsync();
        var (_, secret) = await CreateAsync(stranger, _allScopes);
        using var client = Bearer(host, secret);

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, $"/api/v1/calendars/{calendar}"));
    }

    [Theory]
    [InlineData("GET", "/api/v1/api-tokens")]
    [InlineData("POST", "/api/v1/api-tokens")]
    [InlineData("DELETE", "/api/v1/api-tokens/0192f2c4-0000-7000-8000-000000000001")]
    [InlineData("GET", "/api/v1/me/two-factor")]
    [InlineData("POST", "/api/v1/me/two-factor/setup")]
    [InlineData("PATCH", "/api/v1/me")]
    [InlineData("POST", "/api/v1/auth/logout")]
    [InlineData("POST", "/api/v1/groups/0192f2c4-0000-7000-8000-000000000001/transfer")]
    public async Task Account_security_is_closed_to_tokens_with_every_scope(string method, string path)
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var session = await UserAsync(host);
        var (_, secret) = await CreateAsync(session, _allScopes);
        using var client = Bearer(host, secret);
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        if (method is "POST" or "PATCH")
        {
            request.Content = JsonContent.Create(new { name = "x", scopes = _allScopes });
        }

        using var response = await client.SendAsync(request, Ct);

        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
        Assert.Null(problem["requiredScope"]);
    }

    [Fact]
    public async Task Unknown_revoked_and_expired_tokens_are_401()
    {
        var clock = new MutableClock();
        await using var host = await ApiTestHost.StartAsync(postgres, services: s => s.AddSingleton<IClock>(clock));
        using var session = await UserAsync(host);
        var (id, secret) = await CreateAsync(session, "account:read");
        using var client = Bearer(host, secret);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/me"));

        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteAsync(new Uri($"/api/v1/api-tokens/{id}", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteAsync(new Uri($"/api/v1/api-tokens/{id}", UriKind.Relative), Ct)).StatusCode);
        await AssertRefusedAsync(client, ErrorCodes.Unauthenticated);
        using var unknown = Bearer(host, secret[..^4] + "AAAA");
        await AssertRefusedAsync(unknown, ErrorCodes.Unauthenticated);
        using var otherFormat = Bearer(host, "something-else");
        await AssertRefusedAsync(otherFormat, ErrorCodes.Unauthenticated);

        var (_, shortLived) = await CreateAsync(session, "account:read");
        clock.Advance(Duration.FromDays(31));
        using var expired = Bearer(host, shortLived);
        await AssertRefusedAsync(expired, ErrorCodes.TokenExpired);
    }

    [Fact]
    public async Task The_secret_is_shown_once_and_stored_as_a_hash()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var session = await UserAsync(host);
        var (id, secret) = await CreateAsync(session, "account:read");
        using var client = Bearer(host, secret);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/me"));

        var list = await session.GetStringAsync(new Uri("/api/v1/api-tokens", UriKind.Relative), Ct);
        Assert.DoesNotContain(secret, list, StringComparison.Ordinal);
        var item = Assert.Single(JsonNode.Parse(list)!["items"]!.AsArray())!;
        Assert.Equal(secret[..13], (string?)item["prefix"]);
        Assert.NotNull(item["lastUsedAt"]);

        var userId = (Guid)(await session.GetFromJsonAsync<JsonNode>("/api/v1/me", Ct))!["id"]!;
        var audit = await host.AuditEventsAsync(userId);
        Assert.Contains(audit, e => e.Action == "user.api_token_created");
        var stored = await host.QueryAsync(db => db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == id, Ct));
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)), stored.TokenHash);
    }

    [Fact]
    public async Task Free_allows_one_read_only_token()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "0"; // new accounts are on Free
        });
        using var session = await UserAsync(host);

        using var write = await PostAsync(session, "events:read", "events:write");
        await ProblemResponse.AssertProblemAsync(write, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
        await CreateAsync(session, "events:read");
        using var second = await PostAsync(session, "events:read");
        var problem = await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        Assert.Equal("api_tokens", (string?)problem["limit"]!["key"]);
    }

    [Fact]
    public async Task After_a_downgrade_the_newest_tokens_are_refused_and_write_scopes_have_no_effect()
    {
        var database = new Dictionary<string, string?>(StringComparer.Ordinal);
        await using var host = await ApiTestHost.StartAsync(postgres, s =>
        {
            foreach (var (key, value) in s)
            {
                database[key] = value;
            }
        });
        using var session = await UserAsync(host);
        var (_, oldest) = await CreateAsync(session, "calendars:read", "calendars:write");
        var (_, newest) = await CreateAsync(session, "calendars:read");

        // The same database served under Free.
        await using var free = new HostFactory<SCalendarPlus.Api.Program>(new Dictionary<string, string?>(database, StringComparer.Ordinal) { ["Billing:Provider"] = "stripe", ["Plans:TrialDays"] = "0" });
        using var first = Authorized(free.CreateClient(), oldest);
        using var second = Authorized(free.CreateClient(), newest);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(first, "/api/v1/calendars"));
        using var create = await first.PostAsJsonAsync("/api/v1/calendars", new { name = "New", defaultTimeZone = "Europe/Berlin" }, Ct);
        await ProblemResponse.AssertProblemAsync(create, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
        using var refused = await second.GetAsync(new Uri("/api/v1/calendars", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
    }

    [Fact]
    public async Task Resetting_the_password_revokes_all_tokens()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        var email = ApiTestHost.UniqueEmail();
        await host.CreateUserAsync(email);
        using var session = await host.SignedInClientAsync(email);
        var (_, secret) = await CreateAsync(session, "account:read");
        using var anonymous = host.CreateClient();

        await anonymous.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email }, Ct);
        var (_, userId, token) = ApiTestHost.LinkIn(await host.SingleEmailToAsync(email));
        using var reset = await anonymous.PostAsJsonAsync("/api/v1/auth/reset-password", new { userId, token, newPassword = "another long password" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using var client = Bearer(host, secret);
        await AssertRefusedAsync(client, ErrorCodes.Unauthenticated);
    }

    [Fact]
    public async Task Requests_are_limited_per_token_with_headers()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, s => s["RateLimiting:TokenPlans:SelfHost"] = "2");
        using var session = await UserAsync(host);
        var (_, limitedSecret) = await CreateAsync(session, "account:read");
        var (_, otherSecret) = await CreateAsync(session, "account:read");
        using var client = Bearer(host, limitedSecret);
        using var other = Bearer(host, otherSecret);
        var me = new Uri("/api/v1/me", UriKind.Relative);

        using var first = await client.GetAsync(me, Ct);
        Assert.Equal("2", first.Headers.GetValues("RateLimit-Limit").Single());
        Assert.Equal("1", first.Headers.GetValues("RateLimit-Remaining").Single());
        using var second = await client.GetAsync(me, Ct);
        using var limited = await client.GetAsync(me, Ct);

        await ProblemResponse.AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, ErrorCodes.RateLimited);
        Assert.Equal("0", limited.Headers.GetValues("RateLimit-Remaining").Single());
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(other, "/api/v1/me"));
    }

    [Theory]
    [InlineData("""{ "name": " ", "scopes": ["events:read"] }""", "name")]
    [InlineData("""{ "name": "CLI", "scopes": [] }""", "scopes")]
    [InlineData("""{ "name": "CLI", "scopes": ["events:admin"] }""", "scopes")]
    [InlineData("""{ "name": "CLI", "scopes": ["events:read"], "expiresInDays": 367 }""", "expiresInDays")]
    public async Task Invalid_requests_are_400(string json, string field)
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var session = await UserAsync(host);

        using var response = await session.PostAsync(new Uri("/api/v1/api-tokens", UriKind.Relative), new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.NotNull(problem["errors"]![field]);
    }

    private static async Task<HttpClient> UserAsync(ApiTestHost host)
    {
        var email = ApiTestHost.UniqueEmail();
        await host.CreateUserAsync(email);
        return await host.SignedInClientAsync(email);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient session, params string[] scopes) =>
        session.PostAsJsonAsync("/api/v1/api-tokens", new { name = "CLI", scopes, expiresInDays = 30 }, Ct);

    private static async Task<(Guid Id, string Secret)> CreateAsync(HttpClient session, params string[] scopes)
    {
        using var response = await PostAsync(session, scopes);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        return ((Guid)body["apiToken"]!["id"]!, (string)body["token"]!);
    }

    private static HttpClient Bearer(ApiTestHost host, string secret) => Authorized(host.CreateClient(csrfHeader: false), secret);

    private static HttpClient Authorized(HttpClient client, string secret)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return client;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        return response.StatusCode;
    }

    private static async Task AssertRefusedAsync(HttpClient client, string code)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/me", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Unauthorized, code);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }
}
