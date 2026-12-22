using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Core.Billing;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Billing;

/// <summary>Plans given by an instance admin without a subscription. Free allows 2 calendars here.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class PlanGrantTests(PostgresFixture postgres) : IAsyncDisposable
{
    private static readonly Guid _admin = Guid.CreateVersion7();

    private readonly FakeStripe _stripe = new();
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost? _host;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ApiTestHost Host => _host ?? throw new InvalidOperationException("Start the host first.");

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _stripe.Dispose();
    }

    [Fact]
    public async Task A_grant_gives_pro_until_it_is_revoked()
    {
        await StartAsync();
        var (olgaId, olga) = await PersonAsync("Olga");
        Assert.Equal("free", await PlanAsync(olga));

        var grant = await GrantAsync(BillingSubjectType.User, olgaId, note: " Invoice 17 ");

        Assert.Equal("Invoice 17", grant.Note);
        Assert.Equal("pro", await PlanAsync(olga));
        for (var i = 0; i < 3; i++)
        {
            await olga.CreateCalendarAsync($"Calendar {i}");
        }

        var billing = await GetAsync(olga, "/api/v1/billing/subscription");
        Assert.Equal("pro", (string?)billing["grant"]!["plan"]);
        Assert.Null(billing["grant"]!["endsAt"]);
        Assert.Null(billing["subscription"]);
        Assert.False((bool)billing["checkoutAvailable"]!);
        Assert.DoesNotContain("Invoice", billing.ToJsonString(), StringComparison.Ordinal);
        using (var checkout = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/billing/checkout-session", new { interval = "month" }))
        {
            await ProblemResponse.AssertProblemAsync(checkout, HttpStatusCode.Conflict, ErrorCodes.SubscriptionExists);
        }

        await UseAsync(s => s.RevokeAsync(grant.Id, Ct));
        await UseAsync(s => s.RevokeAsync(grant.Id, Ct)); // again: nothing happens

        Assert.Equal("free", await PlanAsync(olga));
        Assert.Equal(1, await FrozenAsync(olga));
        Assert.True((bool)(await GetAsync(olga, "/api/v1/billing/subscription"))["checkoutAvailable"]!);
        Assert.Equal(["plan_grant.created", "plan_grant.revoked"], (await Host.AuditEventsAsync("plan_grant", grant.Id)).Select(e => e.Action).Order());
    }

    [Fact]
    public async Task It_ends_by_itself_and_a_new_one_replaces_it()
    {
        await StartAsync();
        var (olgaId, olga) = await PersonAsync("Olga");
        var end = SystemClock.Instance.GetCurrentInstant() + Duration.FromDays(30);
        var first = await GrantAsync(BillingSubjectType.User, olgaId);
        var second = await GrantAsync(BillingSubjectType.User, olgaId, end);

        var all = await UseAsync(s => s.ListAsync(BillingSubjectType.User, olgaId, Ct));
        Assert.Equal([second.Id, first.Id], all.Select(g => g.Id));
        Assert.Equal([false, true], all.Select(g => g.RevokedAt is not null));
        Assert.NotNull((await GetAsync(olga, "/api/v1/billing/subscription"))["grant"]!["endsAt"]);
        for (var i = 0; i < 3; i++)
        {
            await olga.CreateCalendarAsync($"Calendar {i}");
        }

        await Host.ExecuteSqlAsync($"UPDATE plan_grants SET ends_at = now() - interval '1 minute' WHERE id = {second.Id}");

        Assert.Equal("free", await PlanAsync(olga));
        await using (var scope = Host.Api.Services.CreateAsyncScope())
        {
            var job = ActivatorUtilities.CreateInstance<PlanEnforcementJobHandler>(scope.ServiceProvider);
            await job.HandleAsync(new JobContext(Guid.Empty, job.Type, 1, 1, "{}"), Ct);
        }

        Assert.Equal(1, await FrozenAsync(olga));
    }

    [Fact]
    public async Task An_organization_gets_team_and_takes_groups()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        using var created = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Sports club" });
        var org = Guid.Parse((string)(await created.JsonAsync())["id"]!);

        await GrantAsync(BillingSubjectType.Organization, org);

        using var brought = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}");
        Assert.Equal(HttpStatusCode.NoContent, brought.StatusCode);
        Assert.Equal("team", (string?)(await GetAsync(olga, $"/api/v1/orgs/{org}/entitlements"))["plan"]);
        Assert.Equal("team", (string?)(await GetAsync(olga, $"/api/v1/orgs/{org}/subscription"))["grant"]!["plan"]);
        Assert.Equal("free", await PlanAsync(olga)); // the organization's, not hers
    }

    [Fact]
    public async Task Refused_for_payers_unknown_subjects_and_bad_values()
    {
        await StartAsync();
        var (olgaId, olga) = await PersonAsync("Olga");
        var yesterday = SystemClock.Instance.GetCurrentInstant() - Duration.FromDays(1);
        await AssertRefusedAsync(ErrorCodes.ValidationFailed, olgaId, yesterday);
        await AssertRefusedAsync(ErrorCodes.ValidationFailed, olgaId, note: new string('x', PlanGrant.MaxNoteLength + 1));
        await AssertRefusedAsync(ErrorCodes.NotFound, Guid.CreateVersion7());
        Assert.Equal(ErrorCodes.NotFound, (await Assert.ThrowsAsync<AppException>(() => UseAsync(s => s.RevokeAsync(Guid.CreateVersion7(), Ct)))).Code);

        using (var checkout = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/billing/checkout-session", new { interval = "month" }))
        {
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month");
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        await AssertRefusedAsync(ErrorCodes.SubscriptionExists, olgaId);
    }

    [Fact]
    public async Task An_admin_gives_and_takes_back_through_the_console()
    {
        await StartAsync();
        var adminEmail = ApiTestHost.UniqueEmail("ada");
        var adaId = await Host.CreateUserAsync(adminEmail, displayName: "Ada");
        var ada = await Host.SignedInClientAsync(adminEmail);
        _clients.Add(ada);
        await Host.ExecuteSqlAsync($"UPDATE users SET is_admin = true, two_factor_enabled = true WHERE id = {adaId}");
        var (olgaId, olga) = await PersonAsync("Olga");
        using var created = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Sports 100%" });
        var org = Guid.Parse((string)(await created.JsonAsync())["id"]!);

        var found = Assert.Single((await GetAsync(ada, "/api/v1/admin/organizations?search=0%25"))["items"]!.AsArray())!;
        Assert.Equal((org, 1, 0), ((Guid)found["id"]!, (int)found["memberCount"]!, (int)found["groupCount"]!));
        Assert.Empty((await GetAsync(ada, "/api/v1/admin/organizations?search=_"))["items"]!.AsArray());

        foreach (var (type, id, plan) in new[] { ("user", olgaId, "pro"), ("organization", org, "team") })
        {
            using var given = await ada.SendJsonAsync(HttpMethod.Post, "/api/v1/admin/plan-grants", new { subjectType = type, subjectId = id, endsAt = "2099-12-31T23:59:59+01:00", note = "Invoice 17" });
            Assert.Equal(HttpStatusCode.OK, given.StatusCode);
            var listed = await GetAsync(ada, $"/api/v1/admin/plan-grants?subjectType={type}&subjectId={id}");
            Assert.Equal((true, false), ((bool)listed["enabled"]!, (bool)listed["subscribed"]!));
            var grant = Assert.Single(listed["items"]!.AsArray())!;
            Assert.Equal((plan, true, "Invoice 17"), ((string?)grant["plan"], (bool)grant["active"]!, (string?)grant["note"]));
            Assert.Equal(adaId, Assert.Single(await Host.AuditEventsAsync("plan_grant", (Guid)grant["id"]!)).ActorUserId);
        }

        var details = await GetAsync(ada, $"/api/v1/admin/organizations/{org}");
        Assert.Equal(("team", "Olga"), ((string?)details["plan"], (string?)Assert.Single(details["owners"]!.AsArray())!["displayName"]));
        Assert.Equal("pro", (string?)(await GetAsync(ada, $"/api/v1/admin/users/{olgaId}"))["plan"]);

        var current = (Guid)(await GetAsync(ada, $"/api/v1/admin/plan-grants?subjectType=user&subjectId={olgaId}"))["items"]![0]!["id"]!;
        using (var revoked = await ada.SendJsonAsync(HttpMethod.Delete, $"/api/v1/admin/plan-grants/{current}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        }

        Assert.Equal("free", await PlanAsync(olga));
        using var bad = await ada.SendJsonAsync(HttpMethod.Post, "/api/v1/admin/plan-grants", new { subjectType = "group", subjectId = org });
        await ProblemResponse.AssertProblemAsync(bad, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task An_admin_gives_a_reseller_own_branding_in_a_custom_size()
    {
        await StartAsync();
        var (adaId, ada) = await PersonAsync("Ada");
        await Host.ExecuteSqlAsync($"UPDATE users SET is_admin = true, two_factor_enabled = true WHERE id = {adaId}");
        var (olgaId, olga) = await PersonAsync("Olga");
        Task<HttpResponseMessage> GiveAsync(object body) => ada.SendJsonAsync(HttpMethod.Post, "/api/v1/admin/plan-grants", body);

        using (var plan = await GiveAsync(new { subjectType = "user", subjectId = olgaId }))
        using (var branding = await GiveAsync(new { subjectType = "user", subjectId = olgaId, addOn = "branding", maxBrands = 20, maxPagesPerBrand = 10 }))
        {
            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (plan.StatusCode, branding.StatusCode));
        }

        var listed = await GetAsync(ada, $"/api/v1/admin/plan-grants?subjectType=user&subjectId={olgaId}");
        Assert.False((bool)listed["brandingSubscribed"]!);
        Assert.Equal(
            [("branding", 20, 10, true), (null, null, null, true)],
            listed["items"]!.AsArray().Select(g => ((string?)g!["addOn"], (int?)g["maxBrands"], (int?)g["maxPagesPerBrand"], (bool)g["active"]!)));
        var brands = await GetAsync(olga, "/api/v1/brands");
        Assert.Equal((20, 10), ((int?)brands["maxBrands"], (int?)brands["maxPagesPerBrand"]));
        Assert.Equal("pro", await PlanAsync(olga));

        foreach (var body in new object[]
        {
            new { subjectType = "user", subjectId = olgaId, addOn = "seats" },
            new { subjectType = "user", subjectId = olgaId, maxBrands = 5 },
            new { subjectType = "user", subjectId = olgaId, addOn = "branding", maxBrands = 0 },
        })
        {
            using var bad = await GiveAsync(body);
            await ProblemResponse.AssertProblemAsync(bad, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }
    }

    [Fact]
    public async Task Deleting_the_account_deletes_its_grants_and_those_of_an_organization_it_was_alone_in()
    {
        await StartAsync();
        var (olgaId, olga) = await PersonAsync("Olga");
        using var created = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Sports club" });
        await GrantAsync(BillingSubjectType.User, olgaId, note: "Invoice 17");
        await GrantAsync(BillingSubjectType.Organization, Guid.Parse((string)(await created.JsonAsync())["id"]!));

        await Host.ExecuteSqlAsync($"UPDATE users SET deleted_at = date_trunc('second', now()) - interval '15 days' WHERE id = {olgaId}");
        var requestedAt = await Host.QueryAsync(db => db.Users.AsNoTracking().Where(u => u.Id == olgaId).Select(u => u.DeletedAt).SingleAsync(Ct));
        await using (var scope = Host.Api.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccountPurgeService>().PurgeAsync(olgaId, requestedAt!.Value, Ct));
        }

        Assert.False(await Host.QueryAsync(db => db.PlanGrants.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Refused_without_billing()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        var (olgaId, _) = await PersonAsync("Olga");
        await AssertRefusedAsync(ErrorCodes.Conflict, olgaId);
    }

    private async Task StartAsync() =>
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                FakeStripe.Configure(s);
                s["Plans:TrialDays"] = "0";
                s["Plans:Free:OwnedCalendars"] = "2";
            },
            _stripe.Register);

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return ((await Host.FindUserAsync(email)).Id, client);
    }

    private Task<PlanGrant> GrantAsync(BillingSubjectType type, Guid subjectId, Instant? endsAt = null, string? note = null, AddOn? addOn = null) =>
        UseAsync(s => s.GrantAsync(_admin, type, subjectId, endsAt, note, addOn, cancellationToken: Ct));

    private async Task AssertRefusedAsync(string code, Guid userId, Instant? endsAt = null, string? note = null) =>
        Assert.Equal(code, (await Assert.ThrowsAsync<AppException>(() => GrantAsync(BillingSubjectType.User, userId, endsAt, note))).Code);

    private async Task<T> UseAsync<T>(Func<PlanGrantService, Task<T>> use)
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<PlanGrantService>());
    }

    private static async Task<string?> PlanAsync(HttpClient client) => (string?)(await GetAsync(client, "/api/v1/me/entitlements"))["plan"];

    private static async Task<int> FrozenAsync(HttpClient client) =>
        (await GetAsync(client, "/api/v1/calendars"))["items"]!.AsArray().Count(c => (bool)c!["frozen"]!);

    private static async Task<JsonNode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }
}
