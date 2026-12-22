using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;
using static SCalenderPlus.IntegrationTests.Infrastructure.FakeIdentityProvider;

namespace SCalenderPlus.IntegrationTests.Auth;

/// <summary>Issue #8: login with Google and Microsoft.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed partial class ExternalLoginTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Complete = "/api/v1/auth/external/complete";
    private const string Confirm = "/api/v1/auth/external/confirm";
    private const string Logins = "/api/v1/me/external-logins";

    private readonly FakeIdentityProvider _google = new("google");
    private readonly FakeIdentityProvider _microsoft = new("microsoft");
    private ApiTestHost _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _google.Dispose();
        _microsoft.Dispose();
    }

    [Fact]
    public async Task Without_configuration_there_is_no_external_login()
    {
        await using var host = await ApiTestHost.StartAsync(postgres);
        using var client = host.CreateClient();

        Assert.Empty(await ProvidersAsync(client));
        using var challenge = await client.GetAsync(Relative("/api/v1/auth/external/google"), Ct);
        await ProblemResponse.AssertProblemAsync(challenge, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Half_a_configuration_stops_the_start()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var host = await ApiTestHost.StartAsync(postgres, s => s["Auth:External:Google:ClientId"] = "id");
        });

        Assert.Contains("Auth:External:Google", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_browser_is_sent_to_the_provider_for_identity_only()
    {
        using var browser = _host.CreateClient();
        Assert.Equal(["google", "microsoft"], await ProvidersAsync(browser));

        using var challenge = await browser.GetAsync(Relative("/api/v1/auth/external/google"), Ct);

        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.Equal("https://app.example.test/api/v1/auth/external/google/callback", query["redirect_uri"]);
        Assert.Equal("openid email profile", query["scope"]);
        Assert.Equal("code", query["response_type"]);
    }

    [Fact]
    public async Task The_first_login_creates_an_account_and_later_ones_find_it_by_subject()
    {
        var email = UniqueGmail();
        using var browser = _host.CreateClient();
        Assert.Equal("/login/external?next=%2Fgroups&remember=true", await _google.SignInAsync(browser, GoogleAccount(email, "subject-1"), "?next=/groups&remember=true"));

        var user = (await SucceedAsync(browser, Complete, new { locale = "de", timeZone = "Europe/Berlin" }))["user"]!;
        Assert.Equal(email, (string?)user["email"]);
        Assert.True((bool)user["emailVerified"]!);
        Assert.False((bool)user["hasPassword"]!);
        Assert.Equal("Mia Google", (string?)user["displayName"]);
        Assert.Equal("de", (string?)user["locale"]);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);

        // The login is used up; the address at Google changes, the account stays.
        await FailAsync(browser, Complete, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid);
        using var other = _host.CreateClient();
        await _google.SignInAsync(other, GoogleAccount(UniqueGmail(), "subject-1"));
        Assert.Equal((string?)user["id"], (string?)(await SucceedAsync(other, Complete))["user"]!["id"]);
        Assert.Empty(await _host.EmailsToAsync(email));
        Assert.Equal(
            ["user.registered", "user.external_login_added", "user.login_succeeded", "user.login_succeeded"],
            (await _host.AuditEventsAsync(Guid.Parse((string)user["id"]!))).Select(e => e.Action));
    }

    [Fact]
    public async Task An_existing_account_is_linked_only_by_its_mailbox_owner_in_the_same_browser()
    {
        var email = UniqueGmail();
        var userId = await _host.CreateUserAsync(email);
        using var browser = _host.CreateClient();
        await _google.SignInAsync(browser, GoogleAccount(email));

        var sent = await SucceedAsync(browser, Complete);
        Assert.Equal(email, (string?)sent["confirmationSentTo"]);
        Assert.Null(sent["user"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);

        var token = await TokenSentToAsync(email);
        using (var victim = _host.CreateClient())
        {
            // Opened elsewhere, with no login or with another one: nothing happens.
            await FailAsync(victim, Confirm, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid, new { token });
            await _google.SignInAsync(victim, GoogleAccount(email));
            await FailAsync(victim, Confirm, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid, new { token });
        }

        await FailAsync(browser, Confirm, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid, new { token = token[..^4] + "AAAA" });
        var user = (await SucceedAsync(browser, Confirm, new { token }))["user"]!;
        Assert.Equal(userId, Guid.Parse((string)user["id"]!));
        Assert.True((bool)user["hasPassword"]!);
    }

    [Fact]
    public async Task An_address_the_provider_does_not_vouch_for_gets_the_same_answer_with_and_without_account()
    {
        var known = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(known);
        foreach (var email in new[] { known, ApiTestHost.UniqueEmail("new") })
        {
            foreach (var (provider, claims) in new[]
            {
                (_google, GoogleAccount(email)), // verified once, but neither Gmail nor Workspace
                (_google, GoogleAccount(email, verified: false, hostedDomain: "example.test")),
                (_microsoft, MicrosoftAccount(email)),
            })
            {
                using var browser = _host.CreateClient();
                await provider.SignInAsync(browser, claims);
                var answer = await SucceedAsync(browser, Complete);
                Assert.Equal(email, (string?)answer["confirmationSentTo"]);
                Assert.Null(answer["user"]);
            }
        }

        Assert.Single(await _host.QueryAsync(db => db.Users.AsNoTracking().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Confirming_an_unknown_address_creates_the_account()
    {
        var email = ApiTestHost.UniqueEmail();
        using var browser = _host.CreateClient();
        await _microsoft.SignInAsync(browser, MicrosoftAccount(email));
        await SucceedAsync(browser, Complete);

        var user = (await SucceedAsync(browser, Confirm, new { token = await TokenSentToAsync(email) }))["user"]!;

        Assert.Equal(email, (string?)user["email"]);
        Assert.True((bool)user["emailVerified"]!);
    }

    [Fact]
    public async Task Workspace_and_domain_verified_Microsoft_addresses_need_no_confirmation()
    {
        foreach (var (provider, claims) in new[]
        {
            (_google, GoogleAccount(ApiTestHost.UniqueEmail(), hostedDomain: "example.test")),
            (_microsoft, MicrosoftAccount(ApiTestHost.UniqueEmail(), domainVerified: true)),
        })
        {
            using var browser = _host.CreateClient();
            await provider.SignInAsync(browser, claims);
            Assert.NotNull((await SucceedAsync(browser, Complete))["user"]);
        }
    }

    [Fact]
    public async Task Whoever_registered_an_address_without_owning_it_is_out_once_the_owner_arrives()
    {
        var email = UniqueGmail();
        await _host.CreateUserAsync(email, emailConfirmed: false);
        using var squatter = await _host.SignedInClientAsync(email);
        using var owner = _host.CreateClient();
        await _google.SignInAsync(owner, GoogleAccount(email));
        await SucceedAsync(owner, Complete);

        var user = (await SucceedAsync(owner, Confirm, new { token = await TokenSentToAsync(email) }))["user"]!;

        Assert.True((bool)user["emailVerified"]!);
        Assert.False((bool)user["hasPassword"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await squatter.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
        using var password = await ApiTestHost.LoginAsync(squatter, email);
        Assert.Equal(HttpStatusCode.Unauthorized, password.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_suspended_account_is_refused(bool twoFactor)
    {
        using var browser = twoFactor ? (await UserWithGoogleAndTwoFactorAsync("subject-1")).Browser : await UserWithGoogleAsync("subject-1");
        await _host.QueryAsync(db => db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.SuspendedAt, SystemClock.Instance.GetCurrentInstant()), Ct));
        using var other = _host.CreateClient();
        await _google.SignInAsync(other, GoogleAccount(UniqueGmail(), "subject-1"));

        await FailAsync(other, Complete, HttpStatusCode.Forbidden, ErrorCodes.AccountSuspended);

        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_new_account_needs_the_consent_the_instance_asks_for()
    {
        await using var host = await StartAsync(settings => settings["SignUp:ConsentVersion"] = "2026-12");
        using var browser = host.CreateClient();
        var email = UniqueGmail();
        await _google.SignInAsync(browser, GoogleAccount(email, "consent"));

        await FailAsync(browser, Complete, HttpStatusCode.UnprocessableEntity, ErrorCodes.ConsentRequired);
        await FailAsync(browser, Complete, HttpStatusCode.UnprocessableEntity, ErrorCodes.ConsentRequired, new { consentVersion = "2026-11" });
        Assert.False(await host.QueryAsync(db => db.Users.AnyAsync(u => u.Email == email, Ct)));

        await SucceedAsync(browser, Complete, new { consentVersion = "2026-12" });
        var user = await host.FindUserAsync(email);
        Assert.Equal("2026-12", user.ConsentVersion);
        Assert.NotNull(user.ConsentedAt);

        // Who has an account is not asked again.
        using var later = host.CreateClient();
        await _google.SignInAsync(later, GoogleAccount(email, "consent"));
        await SucceedAsync(later, Complete);
    }

    [Fact]
    public async Task Closed_sign_up_creates_no_account_but_existing_ones_sign_in()
    {
        await using var host = await StartAsync(settings => settings["Features:sign_up"] = "false");
        var email = UniqueGmail();
        await host.CreateUserAsync(email);
        using var known = host.CreateClient();
        await _google.SignInAsync(known, GoogleAccount(email, "known"));
        await SucceedAsync(known, Complete);
        await SucceedAsync(known, Confirm, new { token = await TokenSentToAsync(email, host) });

        using var stranger = host.CreateClient();
        await _google.SignInAsync(stranger, GoogleAccount(UniqueGmail(), "stranger"));
        await FailAsync(stranger, Complete, HttpStatusCode.Forbidden, ErrorCodes.FeatureDisabled);

        Assert.Single(await host.QueryAsync(db => db.Users.AsNoTracking().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Two_factor_authentication_still_applies()
    {
        var (browser, secret) = await UserWithGoogleAndTwoFactorAsync("subject-2fa");
        browser.Dispose();
        using var other = _host.CreateClient();
        await _google.SignInAsync(other, GoogleAccount(UniqueGmail(), "subject-2fa"));

        var answer = await SucceedAsync(other, Complete);
        Assert.True((bool)answer["twoFactorRequired"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);

        using var second = await other.PostAsJsonAsync("/api/v1/auth/login/2fa", new { code = Totp.Compute(secret) }, Ct);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Cancelling_or_a_forged_answer_returns_to_the_app_with_an_error()
    {
        using var browser = _host.CreateClient();
        var (code, state) = await _google.StartAsync(browser, GoogleAccount(UniqueGmail()), "?next=/groups");
        Assert.Equal("/login/external?next=%2Fgroups&error=failed", await _google.ReturnAsync(browser, "error=access_denied&state=" + Uri.EscapeDataString(state)));
        Assert.Equal("/login/external?error=failed", await _google.ReturnAsync(browser, $"code={code}&state=forged"));

        // Someone else's answer (login CSRF): this browser did not start it.
        using var victim = _host.CreateClient();
        var foreign = await _google.StartAsync(browser, GoogleAccount(UniqueGmail()));
        Assert.EndsWith("error=failed", await _google.ReturnAsync(victim, $"code={foreign.Code}&state={Uri.EscapeDataString(foreign.State)}"), StringComparison.Ordinal);
        await FailAsync(victim, Complete, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid);
    }

    [Fact]
    public async Task A_Microsoft_token_must_come_from_the_tenant_it_names()
    {
        var claims = MicrosoftAccount(ApiTestHost.UniqueEmail(), domainVerified: true);
        claims["iss"] = MicrosoftIssuer(Guid.NewGuid().ToString());
        using var browser = _host.CreateClient();
        Assert.EndsWith("error=failed", await _microsoft.SignInAsync(browser, claims), StringComparison.Ordinal);

        // A key that Microsoft publishes for another tenant only.
        using var foreignKey = new FakeIdentityProvider("microsoft") { KeyIssuer = MicrosoftIssuer(Guid.NewGuid().ToString()) };
        await using var host = await ApiTestHost.StartAsync(postgres, Configure, foreignKey.Register);
        using var other = host.CreateClient();
        Assert.EndsWith("error=failed", await foreignKey.SignInAsync(other, MicrosoftAccount(ApiTestHost.UniqueEmail())), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_address_or_a_disposable_one_creates_no_account()
    {
        using var browser = _host.CreateClient();
        var claims = GoogleAccount(UniqueGmail());
        claims.Remove("email");
        await _google.SignInAsync(browser, claims);
        await FailAsync(browser, Complete, HttpStatusCode.UnprocessableEntity, ErrorCodes.ExternalEmailMissing);

        await _google.SignInAsync(browser, GoogleAccount("mia@mailinator.com"));
        await FailAsync(browser, Complete, HttpStatusCode.UnprocessableEntity, ErrorCodes.EmailDomainNotAllowed);
        Assert.Empty(await _host.QueryAsync(db => db.Users.AsNoTracking().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Without_email_an_existing_account_is_linked_in_the_settings()
    {
        await using var host = await StartAsync(s => s["Email:Enabled"] = "false");
        var email = UniqueGmail();
        await host.CreateUserAsync(email);
        using var browser = host.CreateClient();
        await _google.SignInAsync(browser, GoogleAccount(email));
        await FailAsync(browser, Complete, HttpStatusCode.Conflict, ErrorCodes.EmailDisabled);

        await _microsoft.SignInAsync(browser, MicrosoftAccount(ApiTestHost.UniqueEmail()));
        Assert.False((bool)(await SucceedAsync(browser, Complete))["user"]!["emailVerified"]!);
    }

    [Fact]
    public async Task Logins_are_linked_and_removed_in_the_settings()
    {
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        using var client = await _host.SignedInClientAsync(email);
        var google = GoogleAccount(UniqueGmail());

        // A login that was not started from the settings of this account cannot be linked.
        await _google.SignInAsync(client, google);
        await FailAsync(client, Logins, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid, new { password = ApiTestHost.Password });

        Assert.Equal("/settings/security?link=google", await _google.SignInAsync(client, google, "?link=true"));
        await FailAsync(client, Logins, HttpStatusCode.Forbidden, ErrorCodes.ReauthenticationFailed, new { password = "wrong password 123" });
        using (var linked = await client.PostAsJsonAsync(Logins, new { password = ApiTestHost.Password }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, linked.StatusCode);
        }

        var item = Assert.Single(JsonNode.Parse(await client.GetStringAsync(Relative(Logins), Ct))!["items"]!.AsArray())!;
        Assert.Equal(("google", (string)google["email"]), ((string?)item["provider"], (string?)item["email"]));

        // One login per provider, and one account per login.
        await _google.SignInAsync(client, GoogleAccount(UniqueGmail()), "?link=true");
        await FailAsync(client, Logins, HttpStatusCode.Conflict, ErrorCodes.Conflict, new { password = ApiTestHost.Password });
        var otherEmail = ApiTestHost.UniqueEmail("ben");
        await _host.CreateUserAsync(otherEmail);
        using (var other = await _host.SignedInClientAsync(otherEmail))
        {
            await _google.SignInAsync(other, google, "?link=true");
            await FailAsync(other, Logins, HttpStatusCode.Conflict, ErrorCodes.Conflict, new { password = ApiTestHost.Password });
        }

        using var elsewhere = await _host.SignedInClientAsync(email);
        using (var removed = await client.DeleteAsync(Relative(Logins + "/google"), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync(Relative("/api/v1/me"), Ct)).StatusCode);
        using var again = await client.DeleteAsync(Relative(Logins + "/google"), Ct);
        await ProblemResponse.AssertProblemAsync(again, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task The_only_way_to_sign_in_cannot_be_removed()
    {
        using var browser = await UserWithGoogleAsync("subject-only");

        using (var only = await browser.DeleteAsync(Relative(Logins + "/google"), Ct))
        {
            await ProblemResponse.AssertProblemAsync(only, HttpStatusCode.Conflict, ErrorCodes.LastSignInMethod);
        }

        // With a passkey the login can go; then the passkey has to stay.
        using var authenticator = new SoftwareAuthenticator();
        var options = await SucceedAsync(browser, "/api/v1/me/passkeys/options");
        using (var added = await browser.PostAsJsonAsync("/api/v1/me/passkeys", new { credential = authenticator.Create(options["options"]!), name = "Key" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        using (var removed = await browser.DeleteAsync(Relative(Logins + "/google"), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        using var passkey = await browser.DeleteAsync(Relative("/api/v1/me/passkeys/" + authenticator.CredentialId), Ct);
        await ProblemResponse.AssertProblemAsync(passkey, HttpStatusCode.Conflict, ErrorCodes.LastSignInMethod);
    }

    [Fact]
    public async Task An_account_without_a_password_confirms_changes_with_a_recent_login()
    {
        using var browser = await UserWithGoogleAsync("subject-old");
        await _host.QueryAsync(db => db.UserSessions.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.CreatedAt, x => x.CreatedAt - NodaTime.Duration.FromMinutes(11)), Ct));

        await FailAsync(browser, "/api/v1/me/passkeys/options", HttpStatusCode.Forbidden, ErrorCodes.RecentLoginRequired);
        await SucceedAsync(browser, "/api/v1/me/two-factor/setup");
        await FailAsync(browser, "/api/v1/me/two-factor/enable", HttpStatusCode.Forbidden, ErrorCodes.RecentLoginRequired, new { code = "123456" });
    }

    private static string UniqueGmail() => $"mia-{Guid.NewGuid():N}@gmail.com";

    private static Uri Relative(string path) => new(path, UriKind.Relative);

    private static async Task<IEnumerable<string>> ProvidersAsync(HttpClient client) =>
        JsonNode.Parse(await client.GetStringAsync(Relative("/api/v1/auth/external/providers"), Ct))!["providers"]!.AsArray().Select(p => (string)p!);

    private static async Task<JsonNode> SucceedAsync(HttpClient client, string path, object? body = null)
    {
        using var response = await client.PostAsJsonAsync(path, body ?? new { }, Ct);
        var content = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, content);
        return JsonNode.Parse(content)!;
    }

    private static async Task FailAsync(HttpClient client, string path, HttpStatusCode status, string code, object? body = null)
    {
        using var response = await client.PostAsJsonAsync(path, body ?? new { }, Ct);
        await ProblemResponse.AssertProblemAsync(response, status, code);
    }

    [GeneratedRegex(@"https://app\.example\.test/login/external\?token=(?<token>\S+)")]
    private static partial Regex ConfirmationLink();

    private Task<ApiTestHost> StartAsync(Action<Dictionary<string, string?>>? configure = null) => ApiTestHost.StartAsync(
        postgres,
        settings =>
        {
            Configure(settings);
            configure?.Invoke(settings);
        },
        services =>
        {
            _google.Register(services);
            _microsoft.Register(services);
        });

    private async Task<string> TokenSentToAsync(string email, ApiTestHost? host = null) =>
        Uri.UnescapeDataString(ConfirmationLink().Match((await (host ?? _host).SingleEmailToAsync(email)).TextBody).Groups["token"].Value);

    /// <summary>A signed-in user whose account was created by a Google login and has no password.</summary>
    private async Task<HttpClient> UserWithGoogleAsync(string subject)
    {
        var browser = _host.CreateClient();
        await _google.SignInAsync(browser, GoogleAccount(UniqueGmail(), subject));
        await SucceedAsync(browser, Complete);
        return browser;
    }

    private async Task<(HttpClient Browser, string Secret)> UserWithGoogleAndTwoFactorAsync(string subject)
    {
        var browser = await UserWithGoogleAsync(subject);
        var secret = (string)(await SucceedAsync(browser, "/api/v1/me/two-factor/setup"))["sharedKey"]!;
        await SucceedAsync(browser, "/api/v1/me/two-factor/enable", new { code = Totp.Compute(secret) });
        return (browser, secret);
    }
}
