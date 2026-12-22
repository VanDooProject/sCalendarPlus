using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Billing;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Auditing;

/// <summary><c>GET /audit</c> and the deletion of old entries by plan. Who may read what is in the authorization matrix.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class HistoryTests(PostgresFixture postgres) : IAsyncDisposable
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
    public async Task An_event_shows_who_changed_what()
    {
        await StartAsync();
        var (olgaEmail, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        var group = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(group, miaId, GroupRole.Admin);
        var calendar = await olga.CreateCalendarAsync("Club", group);
        var id = await olga.CreateEventIdAsync(EventApi.Timed(calendar, title: "Match"));
        await PatchAsync(mia, id, new { title = "Final", location = "Arena" });
        await olga.SetOverridesAsync(id, EventApi.User(miaId, "read"));

        var history = await HistoryAsync(olga, "event", id);

        var items = history["items"]!.AsArray();
        Assert.Equal(["event.overrides.changed", "event.updated", "event.created"], items.Select(i => (string?)i!["action"]));
        Assert.Equal(["Olga", "Mia", "Olga"], items.Select(i => (string?)i!["actor"]!["name"]));
        Assert.Equal(["Final", "Final", "Match"], items.Select(i => (string?)i!["title"]));
        Assert.Equal(
            [("title", "Match", "Final"), ("location", null, "Arena")],
            Changes(items[1]!).OrderByDescending(c => c.Field));
        var share = Assert.Single(Changes(items[0]!));
        Assert.Equal(("overrides", $"user:{miaId} → read"), (share.Field, share.After));
        Assert.Equal("Mia", (string?)history["names"]![miaId.ToString()]);
        Assert.Empty(items[2]!["changes"]!.AsArray());
        Assert.True((bool)history["canUpgrade"]!);
        Assert.False((bool)(await HistoryAsync(mia, "event", id))["canUpgrade"]!);
        Assert.DoesNotContain(olgaEmail, history.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restored_version_shows_what_it_brought_back()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        await SubscribeAsync(olga, "active"); // restoring needs Pro
        var calendar = await olga.CreateCalendarAsync("Club");
        var id = await olga.CreateEventIdAsync(EventApi.Timed(calendar, title: "Match"));
        await PatchAsync(olga, id, new { title = "Training" });
        for (var i = 0; i < 2; i++)
        {
            using var restored = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{id}/revisions/1/restore", null, "*");
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            var entry = (await HistoryAsync(olga, "event", id))["items"]![0]!;
            Assert.Equal("event.restored", (string?)entry["action"]);
            Assert.Equal(i == 0 ? [("title", "Training", "Match")] : [], Changes(entry)); // the second one was deleted
            using var deleted = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{id}", null, "*");
        }
    }

    [Fact]
    public async Task A_calendar_includes_its_events_also_deleted_ones()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var calendar = await olga.CreateCalendarAsync("Mine");
        var other = await olga.CreateCalendarAsync("Other");
        await olga.CreateEventIdAsync(EventApi.Timed(other, title: "Elsewhere"));
        var id = await olga.CreateEventIdAsync(EventApi.Timed(calendar, title: "Dentist"));
        using (var delete = await olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{id}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        var first = await HistoryAsync(olga, "calendar", calendar, "&limit=2");
        Assert.Equal([("event.deleted", "Dentist"), ("event.created", "Dentist")], Titles(first));
        var second = await HistoryAsync(olga, "calendar", calendar, $"&limit=2&cursor={(string?)first["nextCursor"]}");
        Assert.Equal([("calendar.created", "Mine")], Titles(second));
        Assert.Null(second["nextCursor"]);

        // The event is gone, so it has no history of its own.
        using var gone = await olga.GetAsync(new Uri($"/api/v1/audit?resourceType=event&resourceId={id}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task What_an_event_said_in_its_former_calendar_stays_there()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        var group = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(group, (await Host.FindUserAsync(miaEmail)).Id, GroupRole.Admin);
        var club = await olga.CreateCalendarAsync("Club", group);
        var own = await olga.CreateCalendarAsync("Private");
        var id = await olga.CreateEventIdAsync(EventApi.Timed(own, title: "Secret plan"));
        await PatchAsync(olga, id, new { title = "Barbecue" });
        using (var move = await olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{id}/move", new { targetCalendarId = club }, "*"))
        {
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        }

        await PatchAsync(olga, id, new { title = "Big barbecue" });

        foreach (var (type, resource) in new[] { ("event", id), ("calendar", club) })
        {
            var history = await HistoryAsync(mia, type, resource);
            Assert.Equal(["event.updated", "event.moved"], Titles(history).Select(t => t.Action).Where(a => a!.StartsWith("event.", StringComparison.Ordinal)));
            Assert.DoesNotContain("Secret plan", history.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain(own.ToString(), history.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Entries_older_than_the_plan_allows_are_not_returned()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var calendar = await olga.CreateCalendarAsync("Mine");
        await AgeAsync(calendar, days: 8);
        await olga.CreateEventIdAsync(EventApi.Timed(calendar, title: "New"));

        var free = await HistoryAsync(olga, "calendar", calendar);
        Assert.Equal([("event.created", "New")], Titles(free));
        Assert.Equal(("free", 7), ((string?)free["plan"], (int?)free["historyDays"]));

        await SubscribeAsync(olga, "active");
        var pro = await HistoryAsync(olga, "calendar", calendar);
        Assert.Equal(2, Titles(pro).Count);
        Assert.Equal(("pro", 365), ((string?)pro["plan"], (int?)pro["historyDays"]));
    }

    [Fact]
    public async Task Without_billing_the_history_is_unlimited()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        var (_, olga) = await PersonAsync("Olga");
        var calendar = await olga.CreateCalendarAsync("Mine");
        await AgeAsync(calendar, days: 2000);
        await RunJobAsync();

        var history = await HistoryAsync(olga, "calendar", calendar);

        Assert.Single(Titles(history));
        Assert.Null(history["historyDays"]);
    }

    [Fact]
    public async Task The_daily_job_deletes_what_the_plan_no_longer_covers_after_the_grace_period()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var (miaEmail, mia) = await PersonAsync("Mia");
        await SubscribeAsync(olga, "active");
        var olgas = await olga.CreateCalendarAsync("Olga's");
        var mias = await mia.CreateCalendarAsync("Mia's");
        await AgeAsync(olgas, days: 100);
        await AgeAsync(mias, days: 8);
        var recent = await mia.CreateCalendarAsync("Recent");
        await AgeAsync(recent, days: 6);
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        var signIns = (await Host.AuditEventsAsync(miaId)).Count;

        await RunJobAsync();
        Assert.Empty(await Host.AuditEventsAsync("calendar", mias));
        Assert.Single(await Host.AuditEventsAsync("calendar", recent));
        Assert.Single(await Host.AuditEventsAsync("calendar", olgas));
        Assert.Equal(signIns, (await Host.AuditEventsAsync(miaId)).Count);

        // Olga's plan ends: hidden at once, deleted 30 days later.
        await SubscribeAsync(olga, "canceled");
        Assert.Empty(Titles(await HistoryAsync(olga, "calendar", olgas)));
        await RunJobAsync();
        Assert.Single(await Host.AuditEventsAsync("calendar", olgas));

        await Host.ExecuteSqlAsync($"UPDATE subscriptions SET entitled_until = now() - interval '31 days'");
        await RunJobAsync();
        Assert.Empty(await Host.AuditEventsAsync("calendar", olgas));

        // Account entries do not depend on the plan.
        await Host.ExecuteSqlAsync($"UPDATE audit_events SET at = now() - interval '366 days' WHERE resource_type = 'user'");
        await RunJobAsync();
        Assert.Empty(await Host.AuditEventsAsync(miaId));
    }

    [Fact]
    public async Task The_daily_job_deletes_earlier_versions_the_plan_no_longer_covers()
    {
        await StartAsync();
        var (_, mia) = await PersonAsync("Mia");
        var calendar = await mia.CreateCalendarAsync("Mia's");
        var id = await mia.CreateEventIdAsync(EventApi.Timed(calendar, title: "One"));
        foreach (var title in new[] { "Two", "Three", "Four" })
        {
            await PatchAsync(mia, id, new { title });
        }

        await AgeAsync(id, days: 8);
        await Host.ExecuteSqlAsync($"UPDATE event_revisions SET created_at = now() - make_interval(days => CASE WHEN revision < 4 THEN 8 ELSE 1 END) WHERE event_id = {id}");
        await RunJobAsync();

        // "Three" was the event's content until yesterday.
        Assert.Equal([3, 4], await Host.QueryAsync(db => db.EventRevisions.Where(r => r.EventId == id).Select(r => r.Revision).Order().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Events_and_groups_show_their_history_only_to_those_who_manage_them()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var group = await olga.CreateGroupAsync("Lions");
        var calendar = await olga.CreateCalendarAsync("Club", group);
        var id = await olga.CreateEventIdAsync(EventApi.Timed(calendar));
        var clients = new Dictionary<GroupRole, HttpClient>();
        foreach (var role in new[] { GroupRole.Admin, GroupRole.Member, GroupRole.Viewer })
        {
            var (email, client) = await PersonAsync(role.ToString());
            await Host.AddMemberAsync(group, (await Host.FindUserAsync(email)).Id, role);
            clients[role] = client;
        }

        var (_, stranger) = await PersonAsync("Stranger");
        foreach (var path in new[] { $"resourceType=event&resourceId={id}", $"resourceType=group&resourceId={group}" })
        {
            await AssertStatusAsync(olga, path, HttpStatusCode.OK);
            await AssertStatusAsync(clients[GroupRole.Admin], path, HttpStatusCode.OK);
            await AssertStatusAsync(clients[GroupRole.Member], path, HttpStatusCode.Forbidden);
            await AssertStatusAsync(clients[GroupRole.Viewer], path, HttpStatusCode.Forbidden);
            await AssertStatusAsync(stranger, path, HttpStatusCode.NotFound);
        }

        static async Task AssertStatusAsync(HttpClient client, string query, HttpStatusCode expected)
        {
            using var response = await client.GetAsync(new Uri("/api/v1/audit?" + query, UriKind.Relative), Ct);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_changed_role_says_whose()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        var (miaEmail, _) = await PersonAsync("Mia");
        var miaId = (await Host.FindUserAsync(miaEmail)).Id;
        var group = await olga.CreateGroupAsync("Lions");
        await Host.AddMemberAsync(group, miaId, GroupRole.Viewer);
        using (var change = await olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/groups/{group}/members/{miaId}", new { role = "member" }, "*"))
        {
            Assert.True(change.IsSuccessStatusCode, await change.Content.ReadAsStringAsync(Ct));
        }

        var history = await HistoryAsync(olga, "group", group);

        Assert.Equal(
            [("role", "viewer", "member"), ("userId", miaId.ToString(), miaId.ToString())],
            Changes(history["items"]![0]!).OrderBy(c => c.Field, StringComparer.Ordinal));
        Assert.Equal("Mia", (string?)history["names"]![miaId.ToString()]);
    }

    [Fact]
    public async Task Other_resources_have_no_history()
    {
        await StartAsync();
        var (_, olga) = await PersonAsync("Olga");
        using var response = await olga.GetAsync(new Uri($"/api/v1/audit?resourceType=user&resourceId={Guid.NewGuid()}", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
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

    private async Task SubscribeAsync(HttpClient client, string status)
    {
        if (_stripe.Subscriptions.IsEmpty)
        {
            using var checkout = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/billing/checkout-session", new { interval = "month" });
            Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        }

        _stripe.Subscriptions["sub_1"] = new("sub_1", "cus_1", "price_pro_month") { Status = status };
        using var delivered = await FakeStripe.DeliverAsync(Host, "cus_1");
        Assert.Equal(HttpStatusCode.NoContent, delivered.StatusCode);
    }

    private Task<int> AgeAsync(Guid resource, int days)
    {
        var id = resource.ToString();
        return Host.ExecuteSqlAsync($"UPDATE audit_events SET at = now() - make_interval(days => {days}) WHERE resource_id = {id}");
    }

    private async Task RunJobAsync()
    {
        await using var scope = Host.Api.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<HistoryTrimJobHandler>(scope.ServiceProvider);
        await job.HandleAsync(new JobContext(Guid.Empty, job.Type, 1, 1, "{}"), Ct);
    }

    private static async Task PatchAsync(HttpClient client, Guid eventId, object changes)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", changes, "*");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonNode> HistoryAsync(HttpClient client, string type, Guid id, string query = "")
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/audit?resourceType={type}&resourceId={id}{query}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static List<(string? Action, string? Title)> Titles(JsonNode history) =>
        [.. history["items"]!.AsArray().Select(i => ((string?)i!["action"], (string?)i["title"]))];

    private static List<(string Field, string? Before, string? After)> Changes(JsonNode item) =>
        [.. item["changes"]!.AsArray().Select(c => ((string)c!["field"]!, (string?)c["before"], (string?)c["after"]))];
}
