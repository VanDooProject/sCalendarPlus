using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Billing;

/// <summary>Who counts as an editor: the limit of Free and Pro, and the seats of Team. Free allows 2 editors here.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class SeatTests(PostgresFixture postgres) : IAsyncDisposable
{
    private static readonly object _readOnlyMembers = new { admin = "manage", member = "read", viewer = "read" };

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
    public async Task Members_beyond_the_editors_limit_can_only_join_as_readers()
    {
        await StartAsync();
        var (olga, lions, _) = await FullGroupAsync();
        await olga.CreateCalendarAsync("Club", lions);
        await AssertUsageAsync(olga, "/api/v1/me/entitlements", editors: 2, readers: 0, seats: 3);
        var invites = $"/api/v1/groups/{lions}/invites";

        await AssertEditorsLimitAsync(await olga.SendJsonAsync(HttpMethod.Post, invites, new { role = "member" }));
        using var viewerLink = await olga.SendJsonAsync(HttpMethod.Post, invites, new { role = "viewer" });
        Assert.Equal(HttpStatusCode.Created, viewerLink.StatusCode);

        var (veraId, vera) = await PersonAsync("Vera");
        using (var joined = await vera.SendJsonAsync(HttpMethod.Post, "/api/v1/invites/accept", new { token = TokenOf(await viewerLink.JsonAsync()) }))
        {
            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        }

        await AssertUsageAsync(olga, "/api/v1/me/entitlements", editors: 2, readers: 1, seats: 3);
        await AssertEditorsLimitAsync(await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/groups/{lions}/members/{veraId}", new { role = "member" }, "*"));
        Assert.Equal(GroupRole.Viewer, await Host.RoleOfAsync(lions, veraId));
    }

    [Fact]
    public async Task An_open_invite_is_checked_again_when_somebody_joins()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        await olga.CreateCalendarAsync("Club", lions);
        using var link = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{lions}/invites", new { role = "member", maxUses = 5 });
        var token = TokenOf(await link.JsonAsync());
        var (_, mia) = await PersonAsync("Mia");
        var (noraId, nora) = await PersonAsync("Nora");

        using (var first = await mia.SendJsonAsync(HttpMethod.Post, "/api/v1/invites/accept", new { token }))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        await AssertEditorsLimitAsync(await nora.SendJsonAsync(HttpMethod.Post, "/api/v1/invites/accept", new { token }));
        Assert.Null(await Host.RoleOfAsync(lions, noraId));
    }

    [Fact]
    public async Task Access_to_a_calendar_counts_whoever_gets_it()
    {
        await StartAsync();
        var (olga, lions, miaId) = await FullGroupAsync();
        var (veraId, _) = await PersonAsync("Vera");
        await Host.AddMemberAsync(lions, veraId, GroupRole.Member); // a third member; no calendar yet, so nobody counts

        await AssertEditorsLimitAsync(await CreateCalendarAsync(olga, lions, null));
        using var created = await CreateCalendarAsync(olga, lions, _readOnlyMembers);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var calendar = (Guid)(await created.JsonAsync())["id"]!;
        await AssertUsageAsync(olga, "/api/v1/me/entitlements", editors: 1, readers: 2, seats: 3);

        await AssertEditorsLimitAsync(await olga.SendJsonAsync(
            HttpMethod.Patch, $"/api/v1/calendars/{calendar}", new { groupRoleDefaults = new { admin = "manage", member = "contribute", viewer = "read" } }, "*"));

        // One more editor fits, through a grant to one person; the second does not.
        using (var mias = await SendGrantAsync(olga, calendar, miaId, "contribute"))
        {
            Assert.Equal(HttpStatusCode.Created, mias.StatusCode);
        }

        await AssertEditorsLimitAsync(await SendGrantAsync(olga, calendar, veraId, "contribute"));
        using var read = await SendGrantAsync(olga, calendar, veraId, "read");
        Assert.Equal(HttpStatusCode.Created, read.StatusCode);
        var grantId = (Guid)(await read.JsonAsync())["id"]!;
        await AssertEditorsLimitAsync(await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{calendar}/grants/{grantId}", new { level = "edit" }, "*"));
        await AssertUsageAsync(olga, "/api/v1/me/entitlements", editors: 2, readers: 1, seats: 3);
    }

    [Fact]
    public async Task A_calendar_handed_to_a_group_counts_its_members()
    {
        await StartAsync();
        var (olga, lions, _) = await FullGroupAsync();
        await Host.AddMemberAsync(lions, (await PersonAsync("Vera")).Id, GroupRole.Member);
        var calendar = await olga.CreateCalendarAsync("Own");

        await AssertEditorsLimitAsync(await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendar}/transfer", new { groupId = lions }, "*"));
        using var readOnly = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendar}/transfer", new { groupId = lions, groupRoleDefaults = _readOnlyMembers }, "*");
        Assert.True(readOnly.IsSuccessStatusCode, await readOnly.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_viewer_who_may_edit_one_upcoming_event_is_an_editor()
    {
        await StartAsync();
        var (olga, lions, _) = await FullGroupAsync();
        var (veraId, _) = await PersonAsync("Vera");
        await Host.AddMemberAsync(lions, veraId, GroupRole.Viewer);
        var calendar = await olga.CreateCalendarAsync("Club", lions);
        var upcoming = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        var past = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2020-01-01T10:00:00", end: "2020-01-01T11:00:00"));

        await AssertEditorsLimitAsync(await olga.PutOverridesAsync(upcoming, [EventApi.User(veraId, "edit")]));
        await olga.SetOverridesAsync(upcoming, EventApi.User(veraId, "read"));
        await olga.SetOverridesAsync(past, EventApi.User(veraId, "edit")); // over: does not count
        await AssertUsageAsync(olga, "/api/v1/me/entitlements", editors: 2, readers: 1, seats: 3);
    }

    [Fact]
    public async Task A_deleted_event_does_not_bring_back_an_editor_too_many()
    {
        await StartAsync(trialDays: 30); // restoring needs Pro
        var (olga, lions, _) = await FullGroupAsync();
        var (veraId, _) = await PersonAsync("Vera");
        await Host.AddMemberAsync(lions, veraId, GroupRole.Viewer);
        var calendar = await olga.CreateCalendarAsync("Club", lions, _readOnlyMembers);
        var ev = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        await olga.SetOverridesAsync(ev, EventApi.User(veraId, "edit")); // Olga and Vera
        using (var deleted = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{ev}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        await Host.AddMemberAsync(lions, (await PersonAsync("Adam")).Id, GroupRole.Admin); // took the place
        await AssertEditorsLimitAsync(await RestoreAsync());

        await Host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {lions} AND role = {(int)GroupRole.Admin}");
        using var restored = await RestoreAsync();
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        Task<HttpResponseMessage> RestoreAsync() => olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{ev}/revisions/1/restore", null, "*");
    }

    [Fact]
    public async Task Team_is_charged_for_the_editors_in_its_groups()
    {
        await StartAsync();
        var (olga, lions, _) = await FullGroupAsync();
        var calendar = await olga.CreateCalendarAsync("Club", lions);
        var org = await SubscribedOrganizationAsync(olga);
        using (var brought = await olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/orgs/{org}/groups/{lions}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, brought.StatusCode);
        }

        // Beyond the limit of Free; a viewer counts once they may edit an event.
        foreach (var name in new[] { "Adam", "Nora" })
        {
            await Host.AddMemberAsync(lions, (await PersonAsync(name)).Id, GroupRole.Member);
        }

        var (veraId, _) = await PersonAsync("Vera");
        await Host.AddMemberAsync(lions, veraId, GroupRole.Viewer);
        await AssertUsageAsync(olga, $"/api/v1/orgs/{org}/entitlements", editors: 4, readers: 1, seats: 4);
        var ev = await olga.CreateEventIdAsync(EventApi.Timed(calendar, start: "2099-01-01T10:00:00", end: "2099-01-01T11:00:00"));
        await olga.SetOverridesAsync(ev, EventApi.User(veraId, "edit"));
        await AssertUsageAsync(olga, $"/api/v1/orgs/{org}/entitlements", editors: 5, readers: 0, seats: 5);

        Assert.Equal(3, await PaidSeatsAsync(olga, org));
        await ReconcileAsync();
        Assert.Equal(5, await PaidSeatsAsync(olga, org));
        Assert.Equal("create_prorations", _stripe.Form("POST /v1/subscriptions/sub_1")["proration_behavior"]);

        await ReconcileAsync(); // unchanged: no second update
        Assert.Single(_stripe.Requests, r => r.Operation == "POST /v1/subscriptions/sub_1");

        // And back down, to three at least.
        using (var left = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/orgs/{org}/groups/{lions}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        }

        await ReconcileAsync();
        Assert.Equal(3, await PaidSeatsAsync(olga, org));
    }

    [Theory]
    [InlineData("past_due", "price_team_month")]
    [InlineData("active", "price_pro_month")]
    public async Task Overdue_and_other_subscriptions_keep_their_quantity(string status, string price)
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        await SubscribedOrganizationAsync(olga);
        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", price, status, Quantity: 7);

        await ReconcileAsync();

        Assert.Equal(7, _stripe.Subscriptions["sub_1"].Quantity);
    }

    private async Task StartAsync(int trialDays = 0) =>
        _host = await ApiTestHost.StartAsync(
            postgres,
            s =>
            {
                FakeStripe.Configure(s);
                s["Plans:TrialDays"] = trialDays.ToString(CultureInfo.InvariantCulture);
                s["Plans:Free:Editors"] = s["Plans:Pro:Editors"] = "2";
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

    /// <summary>Olga's group Lions with Mia as member: as many editors as Free allows, once it has a calendar.</summary>
    private async Task<(HttpClient Olga, Guid Lions, Guid MiaId)> FullGroupAsync()
    {
        var (_, olga) = await PersonAsync("Olga");
        var lions = await olga.CreateGroupAsync("Lions");
        var (miaId, _) = await PersonAsync("Mia");
        await Host.AddMemberAsync(lions, miaId, GroupRole.Member);
        return (olga, lions, miaId);
    }

    private async Task<Guid> SubscribedOrganizationAsync(HttpClient client)
    {
        using var created = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/orgs", new { name = "Sports club" });
        var org = Guid.Parse((string)(await created.JsonAsync())["id"]!);
        using var checkout = await client.SendJsonAsync(HttpMethod.Post, $"/api/v1/orgs/{org}/checkout-session", new { interval = "month" });
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_team_month", Quantity: 3);
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
        return org;
    }

    private async Task ReconcileAsync()
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<BillingReconcileJobHandler>(scope.ServiceProvider);
        await job.HandleAsync(new JobContext(Guid.Empty, job.Type, 1, 1, "{}"), Ct);
    }

    private static Task<HttpResponseMessage> CreateCalendarAsync(HttpClient client, Guid groupId, object? groupRoleDefaults) =>
        client.SendJsonAsync(HttpMethod.Post, "/api/v1/calendars", new { name = "Club", defaultTimeZone = "Europe/Berlin", groupId, groupRoleDefaults });

    private static Task<HttpResponseMessage> SendGrantAsync(HttpClient client, Guid calendar, Guid userId, string level) =>
        client.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendar}/grants", new { principal = new { type = "user", id = userId }, level });

    private static string TokenOf(JsonNode created)
    {
        var url = (string)created["url"]!;
        return Uri.UnescapeDataString(url[(url.IndexOf('=', StringComparison.Ordinal) + 1)..]);
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static async Task<int> PaidSeatsAsync(HttpClient client, Guid org) =>
        (int)(await GetAsync(client, $"/api/v1/orgs/{org}/subscription"))["subscription"]!["seats"]!;

    private static async Task AssertUsageAsync(HttpClient client, string path, int editors, int readers, int seats)
    {
        var usage = (await GetAsync(client, path))["usage"]!;
        Assert.Equal((editors, readers, seats), ((int)usage["editors"]!, (int)usage["readers"]!, (int)usage["seats"]!));
    }

    private static async Task AssertEditorsLimitAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var limit = (await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached))["limit"]!;
            Assert.Equal("editors", (string?)limit["key"]);
            Assert.Equal(2, (int)limit["max"]!);
        }
    }
}
