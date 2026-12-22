using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Infrastructure.Erasures;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Billing;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Organizations;

/// <summary>Organizations and whose plan governs their groups. Who may do what is also in the authorization matrix.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class OrganizationTests(PostgresFixture postgres) : IAsyncDisposable
{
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
    public async Task A_group_in_an_organization_uses_its_plan()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        await olga.CreateCalendarAsync("Club", lions);
        await AssertPlanLimitAsync(await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/groups", new { name = "Second" })); // Free: one group
        var org = await CreateOrganizationAsync(olga, "Sports club");

        await SubscribeAsync(olga, org, "active");
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);

        Assert.Equal(org, (Guid?)(await GetAsync(olga, $"/api/v1/groups/{lions}"))["organizationId"]);
        var usage = await GetAsync(olga, $"/api/v1/orgs/{org}/entitlements");
        Assert.Equal("team", (string?)usage["plan"]);
        Assert.Equal((1, 1), ((int)usage["usage"]!["ownedGroups"]!, (int)usage["usage"]!["ownedCalendars"]!));

        // Beyond the three calendars of Olga's own Free plan, and her plan has room again.
        for (var i = 0; i < 4; i++)
        {
            await olga.CreateCalendarAsync($"Team {i}", lions);
        }

        Assert.Equal("team", (string?)(await GetAsync(olga, $"/api/v1/audit?resourceType=group&resourceId={lions}"))["plan"]);
        var own = await GetAsync(olga, "/api/v1/me/entitlements");
        Assert.Equal(("free", 0, 0), ((string?)own["plan"], (int)own["usage"]!["ownedGroups"]!, (int)own["usage"]!["ownedCalendars"]!));
        await olga.CreateGroupAsync("Second");
    }

    [Fact]
    public async Task Without_a_subscription_it_takes_no_groups()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var org = await CreateOrganizationAsync(olga, "Sports club");

        using var refused = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}");

        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
        Assert.Equal("organizations", (string?)problem["feature"]);
        Assert.Null((await GetAsync(olga, $"/api/v1/groups/{lions}"))["organizationId"]);
    }

    [Fact]
    public async Task Checkout_and_portal_are_for_the_organization()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("Olga");
        var org = await CreateOrganizationAsync(olga, "Sports club");

        await SubscribeAsync(olga, org, "active");

        var customer = _stripe.Form("POST /v1/customers");
        Assert.Equal((email, "Sports club"), (customer["email"], customer["name"]));
        Assert.Equal($"organization:{org}", customer["metadata[scal_subject]"]);
        var checkout = _stripe.Form("POST /v1/checkout/sessions");
        Assert.Equal(("price_team_month", "3"), (checkout["line_items[0][price]"], checkout["line_items[0][quantity]"]));
        Assert.Equal($"https://app.example.test/organizations/{org}?checkout=success", checkout["success_url"]);

        var billing = await GetAsync(olga, $"/api/v1/orgs/{org}/subscription");
        Assert.Equal(("team", 3), ((string?)billing["subscription"]!["plan"], (int)billing["subscription"]!["seats"]!));
        Assert.False((bool)billing["checkoutAvailable"]!);
        Assert.Null((await GetAsync(olga, "/api/v1/billing/subscription"))["subscription"]); // not her own
        Assert.Equal("free", (string?)(await GetAsync(olga, "/api/v1/me/entitlements"))["plan"]);
        await SendAsync(olga, HttpMethod.Post, $"/api/v1/orgs/{org}/portal-session", HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_team_ends_or_a_group_leaves_the_limits_apply_again()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var org = await CreateOrganizationAsync(olga, "Sports club");
        await SubscribeAsync(olga, org, "active");
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);
        for (var i = 0; i < 5; i++)
        {
            await olga.CreateCalendarAsync($"Team {i}", lions);
        }

        Assert.Equal(0, await FrozenAsync(olga));
        await SubscribeAsync(olga, org, "canceled");
        Assert.Equal(2, await FrozenAsync(olga)); // Free: three calendars

        await SubscribeAsync(olga, org, "active");
        Assert.Equal(0, await FrozenAsync(olga));

        await SendAsync(olga, HttpMethod.Delete, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);
        Assert.Equal(2, await FrozenAsync(olga)); // Olga's own Free plan
        Assert.Equal(["group.organization_changed", "group.organization_changed", "group.created"],
            (await GetAsync(olga, $"/api/v1/audit?resourceType=group&resourceId={lions}"))["items"]!.AsArray().Select(i => (string?)i!["action"]));
    }

    [Fact]
    public async Task Only_its_billing_owner_brings_a_group_in_and_may_always_take_it_out()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        var lions = await olga.CreateGroupAsync("Lions");
        var mias = await mia.CreateGroupAsync("Mia's");
        await Host.AddMemberAsync(lions, miaId, GroupRole.Owner);
        var org = await CreateOrganizationAsync(olga, "Sports club");
        await SubscribeAsync(olga, org, "active");
        await SetMemberAsync(olga, org, miaId, "admin", HttpStatusCode.NoContent);

        // An owner of the group, but not the one who pays; and a group Olga does not even see.
        await SendAsync(mia, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.Forbidden);
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{mias}", HttpStatusCode.NotFound);

        await SendAsync(mia, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{mias}", HttpStatusCode.NoContent);
        await SendAsync(mia, HttpMethod.Delete, $"/api/v1/orgs/{org}/members/{miaId}", HttpStatusCode.NoContent); // leaves; the group stays
        Assert.Equal("Mia's", (string?)Assert.Single((await GetAsync(olga, $"/api/v1/orgs/{org}/groups"))["items"]!.AsArray())!["name"]);
        await SendAsync(mia, HttpMethod.Get, $"/api/v1/orgs/{org}", HttpStatusCode.NotFound);
        await SendAsync(mia, HttpMethod.Delete, $"/api/v1/orgs/{org}/groups/{mias}", HttpStatusCode.NoContent);
        Assert.Null((await GetAsync(mia, $"/api/v1/groups/{mias}"))["organizationId"]);
    }

    [Fact]
    public async Task Members_get_roles_but_no_access_to_calendars()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        var (strangerEmail, _) = await PersonAsync("Stranger");
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        var strangerId = (await Host.FindUserAsync(strangerEmail)).Id;
        var friends = await olga.CreateGroupAsync("Friends");
        await Host.AddMemberAsync(friends, miaId, GroupRole.Viewer);
        var org = await CreateOrganizationAsync(olga, "Sports club");

        await SetMemberAsync(olga, org, strangerId, "member", HttpStatusCode.BadRequest);
        await SetMemberAsync(olga, org, Guid.CreateVersion7(), "member", HttpStatusCode.BadRequest);
        await SetMemberAsync(olga, org, miaId, "member", HttpStatusCode.NoContent);

        var members = (await GetAsync(mia, $"/api/v1/orgs/{org}/members"))["items"]!.AsArray();
        Assert.Equal([("Olga", "owner"), ("Mia", "member")], members.Select(m => ((string?)m!["displayName"], (string?)m["role"])));
        Assert.All(members, m => Assert.Null(m!["email"]));
        await SetMemberAsync(mia, org, miaId, "admin", HttpStatusCode.Forbidden);

        await SetMemberAsync(olga, org, miaId, "admin", HttpStatusCode.NoContent);
        Assert.Contains(miaEmail, (await GetAsync(mia, $"/api/v1/orgs/{org}/members")).ToJsonString(), StringComparison.Ordinal);
        await SetMemberAsync(mia, org, miaId, "owner", HttpStatusCode.Forbidden);

        // The last owner stays.
        var olgaId = Guid.Parse((string)members[0]!["userId"]!);
        await SetMemberAsync(olga, org, olgaId, "member", HttpStatusCode.Conflict);
        await SetMemberAsync(olga, org, miaId, "owner", HttpStatusCode.NoContent);
        await SetMemberAsync(olga, org, olgaId, "member", HttpStatusCode.NoContent);
        Assert.Equal("member", (string?)(await GetAsync(olga, $"/api/v1/orgs/{org}"))["myRole"]);
    }

    [Fact]
    public async Task It_is_deleted_only_without_groups_and_subscription()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var org = await CreateOrganizationAsync(olga, "Sports club");
        await SubscribeAsync(olga, org, "active");
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);

        await DeleteAsync(HttpStatusCode.Conflict);
        await SendAsync(olga, HttpMethod.Delete, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);
        await DeleteAsync(HttpStatusCode.Conflict);
        await SubscribeAsync(olga, org, "canceled");
        await DeleteAsync(HttpStatusCode.NoContent);
        Assert.Empty((await GetAsync(olga, "/api/v1/orgs"))["items"]!.AsArray());

        async Task DeleteAsync(HttpStatusCode expected)
        {
            using var response = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/orgs/{org}", ifMatch: "*");
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task Deleting_the_last_owners_account_needs_a_successor_and_the_purge_finds_one()
    {
        await StartAsync();
        var (olgaEmail, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        var lions = await olga.CreateGroupAsync("Lions");
        var (olgaId, miaId) = ((await Host.FindUserAsync(olgaEmail)).Id, (await Host.FindUserAsync(miaEmail)).Id);
        await Host.AddMemberAsync(lions, miaId, GroupRole.Owner);
        var org = await CreateOrganizationAsync(olga, "Sports club");
        await SubscribeAsync(olga, org, "active");
        await SetMemberAsync(olga, org, miaId, "member", HttpStatusCode.NoContent);

        var blocker = Assert.Single((await GetAsync(olga, "/api/v1/me/deletion"))["blockers"]!.AsArray())!;
        Assert.Equal(("organization", org, "sole_owner", 1), ((string?)blocker["type"], (Guid)blocker["id"]!, (string?)blocker["reason"], (int)blocker["count"]!));

        // It became the last owner during the grace period.
        await PurgeAsync(olgaId);
        Assert.Equal("owner", (string?)(await GetAsync(mia, $"/api/v1/orgs/{org}"))["myRole"]);
        Assert.Equal(0, await CancelJobsAsync());

        // Alone now: the organization goes with the account, its group is billed to Mia's account until the purge ends it too.
        await SendAsync(mia, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);
        await PurgeAsync(miaId);
        Assert.False(await Host.QueryAsync(db => db.Organizations.AnyAsync(Ct)));
        Assert.False(await Host.QueryAsync(db => db.Groups.AnyAsync(Ct)));
        Assert.Equal(1, await CancelJobsAsync());
        Assert.Equal(1, await Host.QueryAsync(db => db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM erasures WHERE kind = 'organization' AND subject_id = {org}").SingleAsync(Ct)));

        await using var scope = Host.Api.Services.CreateAsyncScope();
        var reconcile = ActivatorUtilities.CreateInstance<BillingReconcileJobHandler>(scope.ServiceProvider); // even if the job got lost
        await reconcile.HandleAsync(new JobContext(Guid.Empty, reconcile.Type, 1, 1, "{}"), Ct);
        Assert.Equal("canceled", _stripe.Subscriptions["sub_1"].Status);
    }

    [Fact]
    public async Task One_that_comes_back_with_a_backup_is_deleted_again_and_its_group_stays()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var org = await CreateOrganizationAsync(olga, "Sports club");
        using (var deleted = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/orgs/{org}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        // As in the backup: the group still belonged to it.
        var returned = await CreateOrganizationAsync(olga, "Sports club");
        await Host.ExecuteSqlAsync($"UPDATE groups SET organization_id = {returned} WHERE id = {lions}");
        await Host.ExecuteSqlAsync($"UPDATE erasures SET subject_id = {returned} WHERE kind = 'organization' AND subject_id = {org}");
        Assert.True(await Host.QueryAsync(db => ErasureReplay.IsNeededAsync(db, Ct)));

        var result = await Host.Api.Services.GetRequiredService<ErasureReplay>().RunAsync(Ct);

        Assert.Equal((1, 1), (result.Organizations, result.Total));
        Assert.False(await Host.QueryAsync(db => db.Organizations.AnyAsync(Ct)));
        Assert.Null((string?)(await GetAsync(olga, $"/api/v1/groups/{lions}"))["organizationId"]);
    }

    [Fact]
    public async Task An_account_alone_in_an_organization_nobody_deleted_is_kept_back_after_a_restore()
    {
        await StartAsync();
        var (email, olga) = await PersonAsync("Olga");
        var olgaId = (await Host.FindUserAsync(email)).Id;
        await CreateOrganizationAsync(olga, "Others joined since");
        await Host.ExecuteSqlAsync($"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ('account', {olgaId}, now())");

        var result = await Host.Api.Services.GetRequiredService<ErasureReplay>().RunAsync(Ct);

        Assert.Equal([$"account {olgaId}"], result.KeptBack);
        Assert.True(await Host.QueryAsync(db => db.Organizations.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Website_calendars_of_its_groups_do_not_count_against_the_billing_owner()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var org = await CreateOrganizationAsync(olga, "Sports club");
        await SubscribeAsync(olga, org, "active");
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);

        await EmbedAsync(await olga.CreateCalendarAsync("Matches", lions), HttpStatusCode.Created);
        await EmbedAsync(await olga.CreateCalendarAsync("Training", lions), HttpStatusCode.Created);
        await EmbedAsync(await olga.CreateCalendarAsync("Mine"), HttpStatusCode.Created); // Free: one
        await EmbedAsync(await olga.CreateCalendarAsync("Mine too"), HttpStatusCode.PaymentRequired);

        async Task EmbedAsync(Guid calendar, HttpStatusCode expected)
        {
            using var response = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendar}/share-links", new { level = "read", embed = true });
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task Renaming_needs_the_current_version()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var org = await CreateOrganizationAsync(olga, "Sports club");
        using var read = await olga.GetAsync(new Uri($"/api/v1/orgs/{org}", UriKind.Relative), Ct);
        var etag = read.Headers.ETag!.Tag;

        using (var renamed = await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/orgs/{org}", new { name = " Club " }, etag))
        {
            Assert.Equal("Club", (string?)(await renamed.JsonAsync())["name"]);
        }

        using var stale = await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/orgs/{org}", new { name = "Other" }, etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        await SendAsync(olga, HttpMethod.Delete, $"/api/v1/orgs/{org}", HttpStatusCode.PreconditionRequired);
    }

    [Theory]
    [InlineData(true)] // Team is not for sale
    [InlineData(false)] // self-hosted: everything unlimited, no subscription needed
    public async Task Availability_follows_the_instance(bool billing)
    {
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                if (billing)
                {
                    FakeStripe.Configure(s);
                    s["Billing:Stripe:Prices:TeamMonthly"] = s["Billing:Stripe:Prices:TeamYearly"] = "";
                }
            },
            _stripe.Register);
        var (_, olga) = await PersonAsync("Olga");
        Assert.Equal(!billing, (bool)(await GetAsync(olga, "/api/v1/orgs"))["canCreate"]!);
        if (billing)
        {
            using var refused = await olga.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Club" });
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            return;
        }

        var org = await CreateOrganizationAsync(olga, "Club");
        var lions = await olga.CreateGroupAsync("Lions");
        await SendAsync(olga, HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}", HttpStatusCode.NoContent);
    }

    private async Task StartAsync() =>
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                FakeStripe.Configure(s);
                s["Plans:TrialDays"] = "0";
            },
            _stripe.Register);

    private async Task<(string Email, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        await Host.CreateUserAsync(email, displayName: name);
        var client = await Host.SignedInClientAsync(email);
        _clients.Add(client);
        return (email, client);
    }

    private static async Task<Guid> CreateOrganizationAsync(HttpClient client, string name)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Guid.Parse((string)(await response.JsonAsync())["id"]!);
    }

    private async Task SubscribeAsync(HttpClient client, Guid org, string status)
    {
        if (_stripe.Subscriptions.IsEmpty)
        {
            using var checkout = await client.SendJsonAsync(HttpMethod.Post, $"/api/v1/orgs/{org}/checkout-session", new { interval = "month" });
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_team_month", status, Quantity: 3);
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private Task<int> CancelJobsAsync() =>
        Host.QueryAsync(db => db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM jobs WHERE type = 'billing.cancel'").SingleAsync(Ct));

    private async Task PurgeAsync(Guid userId)
    {
        await Host.ExecuteSqlAsync($"UPDATE users SET deleted_at = date_trunc('second', now()) - interval '15 days' WHERE id = {userId}");
        var requestedAt = await Host.QueryAsync(db => db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DeletedAt).SingleAsync(Ct));
        await using var scope = Host.Api.Services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AccountPurgeService>().PurgeAsync(userId, requestedAt!.Value, Ct));
    }

    private static async Task SetMemberAsync(HttpClient client, Guid org, Guid userId, string role, HttpStatusCode expected)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Put, $"/api/v1/orgs/{org}/members/{userId}", new { role });
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task SendAsync(HttpClient client, HttpMethod method, string path, HttpStatusCode expected)
    {
        using var response = await client.SendJsonAsync(method, path);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static async Task<int> FrozenAsync(HttpClient client) =>
        (await GetAsync(client, "/api/v1/calendars"))["items"]!.AsArray().Count(c => (bool)c!["frozen"]!);

    private static async Task AssertPlanLimitAsync(HttpResponseMessage response)
    {
        using (response)
        {
            await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        }
    }
}
