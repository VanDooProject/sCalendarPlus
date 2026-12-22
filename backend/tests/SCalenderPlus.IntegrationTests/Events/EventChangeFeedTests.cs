using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;

namespace SCalenderPlus.IntegrationTests.Events;

/// <summary>
/// <c>GET /changes</c> (roadmap M8). Olga owns the group Lions and its calendar "Club"; Mia is a member and reads it.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EventChangeFeedTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private Guid _miaId;
    private Guid _lions;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_, _olga) = await PersonAsync("olga");
        (_miaId, _mia) = await PersonAsync("mia");
        _lions = await _olga.CreateGroupAsync("Lions");
        await _host.AddMemberAsync(_lions, _miaId, GroupRole.Member);
        _club = await _olga.CreateCalendarAsync("Club", _lions);
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _mia.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Created_changed_and_deleted_events_are_listed_once_in_their_current_state()
    {
        var kept = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var removed = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var start = await StartAsync(_mia);
        Assert.Empty((await SinceAsync(_mia, start)).Items);

        await UpdateAsync(kept, "First");
        await UpdateAsync(kept, "Second");
        await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{removed}", ifMatch: "*"));
        var added = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "New"));

        var changes = await SinceAsync(_mia, start);
        Assert.Equal([(kept, "upsert"), (removed, "delete"), (added, "upsert")], changes.Items);
        Assert.False(changes.HasMore);
        var view = changes.Body["items"]![0]!["event"]!;
        Assert.Equal("Second", (string?)view["title"]);
        Assert.Equal((await _mia.GetEventAsync(kept)).Body.ToJsonString(), WithoutEtag(view));
        Assert.Equal((await _mia.GetEventAsync(kept)).ETag, (string?)view["etag"]);
        Assert.Empty((await SinceAsync(_mia, changes.Next)).Items);
    }

    [Fact]
    public async Task An_event_restricted_to_none_is_a_delete_for_the_reader_and_an_upsert_for_the_owner()
    {
        var ev = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var (mia, olga) = (await StartAsync(_mia), await StartAsync(_olga));

        await _olga.SetOverridesAsync(ev, EventApi.Everyone("none"));

        var hidden = await SinceAsync(_mia, mia);
        Assert.Equal([(ev, "delete")], hidden.Items);
        Assert.Null(hidden.Body["items"]![0]!["event"]);
        Assert.Equal([(ev, "upsert")], (await SinceAsync(_olga, olga)).Items);

        await _olga.SetOverridesAsync(ev);
        Assert.Equal([(ev, "upsert")], (await SinceAsync(_mia, hidden.Next)).Items);
    }

    [Fact]
    public async Task Events_the_reader_never_saw_are_not_mentioned()
    {
        var hidden = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        await _olga.SetOverridesAsync(hidden, EventApi.Everyone("none"));
        var start = await StartAsync(_mia);

        await UpdateAsync(hidden, "Surprise party");
        await _olga.SetOverridesAsync(hidden, EventApi.Everyone("none"), EventApi.Group(_lions, "read", "admin"));
        await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{hidden}", ifMatch: "*"));
        await UpdateAsync(await _olga.CreateEventIdAsync(EventApi.Timed(await _olga.CreateCalendarAsync("Private"))), "Not Mia's");

        Assert.Empty((await SinceAsync(_mia, start)).Items);
    }

    [Fact]
    public async Task Moving_an_event_out_of_sight_is_a_delete_and_between_visible_calendars_an_upsert()
    {
        var privateCalendar = await _olga.CreateCalendarAsync("Private");
        var second = await _olga.CreateCalendarAsync("Second", _lions);
        var toSecond = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var toPrivate = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var (all, club) = (await StartAsync(_mia), await StartAsync(_mia, $"&calendarIds={_club}"));

        await AssertStatusAsync(HttpStatusCode.OK, _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{toSecond}/move", new { targetCalendarId = second }, ifMatch: "*"));
        await AssertStatusAsync(HttpStatusCode.OK, _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{toPrivate}/move", new { targetCalendarId = privateCalendar }, ifMatch: "*"));

        Assert.Equal([(toSecond, "upsert"), (toPrivate, "delete")], (await SinceAsync(_mia, all)).Items);
        Assert.Equal([(toSecond, "delete"), (toPrivate, "delete")], (await SinceAsync(_mia, club, $"&calendarIds={_club}")).Items);
    }

    [Fact]
    public async Task Events_shared_from_an_invisible_calendar_are_included()
    {
        var shared = await _olga.CreateEventIdAsync(EventApi.Timed(await _olga.CreateCalendarAsync("Private")));
        await _olga.SetOverridesAsync(shared, EventApi.User(_miaId, "read"));
        var start = await StartAsync(_mia);

        await UpdateAsync(shared, "Changed");
        var changed = await SinceAsync(_mia, start);
        Assert.Equal([(shared, "upsert")], changed.Items);

        await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{shared}", ifMatch: "*"));
        Assert.Equal([(shared, "delete")], (await SinceAsync(_mia, changed.Next)).Items);
    }

    [Theory]
    [InlineData("role defaults")]
    [InlineData("grant")]
    [InlineData("member")]
    [InlineData("shared event")]
    [InlineData("calendarIds")]
    [InlineData("other user")]
    public async Task A_token_ends_when_the_access_behind_it_changes(string change)
    {
        var secret = await _olga.CreateCalendarAsync("Private");
        var ev = await _olga.CreateEventIdAsync(EventApi.Timed(secret));
        var start = await StartAsync(_mia);
        var reader = _mia;
        var query = string.Empty;
        switch (change)
        {
            case "role defaults":
                await AssertStatusAsync(HttpStatusCode.OK, _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{_club}", new { groupRoleDefaults = new { member = "free_busy" } }, ifMatch: "*"));
                break;
            case "grant":
                await _host.GrantAsync(secret, _miaId, CalendarLevel.Read);
                break;
            case "member":
                await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/groups/{_lions}/members/{_miaId}", ifMatch: "*"));
                break;
            case "shared event":
                await _olga.SetOverridesAsync(ev, EventApi.User(_miaId, "read"));
                break;
            case "calendarIds":
                query = $"&calendarIds={_club}";
                break;
            default:
                reader = _olga;
                break;
        }

        using var response = await GetAsync(reader, $"?since={start}{query}");

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Equal("sync_token_invalid", (string?)(await response.JsonAsync())["code"]);
    }

    [Theory]
    [InlineData("?since=nonsense")]
    [InlineData("?limit=0")]
    [InlineData("?limit=1001")]
    public async Task Invalid_parameters_are_refused(string query)
    {
        using var response = await GetAsync(_mia, query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Pages_continue_where_the_previous_one_ended()
    {
        var start = await StartAsync(_mia);
        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            created.Add(await _olga.CreateEventIdAsync(EventApi.Timed(_club, $"Event {i}")));
        }

        var seen = new List<Guid>();
        var (token, pages, more) = (start, 0, true);
        while (more)
        {
            var page = await SinceAsync(_mia, token, "&limit=2");
            seen.AddRange(page.Items.Select(i => i.Id));
            (token, more) = (page.Next, page.HasMore);
            pages++;
        }

        Assert.Equal(created, seen);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task A_change_committed_after_a_later_one_is_not_lost()
    {
        var slow = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var token = await StartAsync(_mia);

        // Another session writes its log row first (lower number) and commits last.
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var insert = new NpgsqlCommand("INSERT INTO calendar_changes (calendar_id, event_id, change, at) VALUES ($1, $2, 0, now())", connection, transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter { Value = _club });
            insert.Parameters.Add(new NpgsqlParameter { Value = slow });
            await insert.ExecuteNonQueryAsync(Ct);
        }

        var fast = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var meanwhile = await SinceAsync(_mia, token, settle: false);
        await transaction.CommitAsync(Ct);
        var after = await SinceAsync(_mia, meanwhile.Next);

        Assert.Equal([(slow, "upsert"), (fast, "upsert")], meanwhile.Items.Concat(after.Items).Order(Comparer<(Guid Id, string)>.Create((a, b) => (a.Id == slow ? 0 : 1) - (b.Id == slow ? 0 : 1))));
    }

    [Fact]
    public async Task An_event_loaded_after_the_token_and_then_deleted_is_a_delete()
    {
        var token = await StartAsync(_mia); // the client gets the token first, then loads the events
        var ev = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        await _mia.GetEventAsync(ev);

        await _olga.SetOverridesAsync(ev, EventApi.Everyone("none"));
        var hidden = await SinceAsync(_mia, token);
        Assert.Equal([(ev, "delete")], hidden.Items);

        await AssertStatusAsync(HttpStatusCode.NoContent, _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{ev}", ifMatch: "*"));
        Assert.Empty((await SinceAsync(_mia, hidden.Next)).Items);
    }

    private async Task UpdateAsync(Guid eventId, string title) =>
        await AssertStatusAsync(HttpStatusCode.OK, _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", new { title }, ifMatch: "*"));

    private async Task<string> StartAsync(HttpClient client, string query = "")
    {
        await SettleAsync();
        using var response = await GetAsync(client, $"?limit=1000{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        Assert.Empty(body["items"]!.AsArray());
        return (string)body["nextToken"]!;
    }

    private async Task<(List<(Guid Id, string Change)> Items, string Next, bool HasMore, JsonNode Body)> SinceAsync(HttpClient client, string token, string query = "", bool settle = true)
    {
        if (settle)
        {
            await SettleAsync();
        }

        using var response = await GetAsync(client, $"?since={token}{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return ([.. body["items"]!.AsArray().Select(i => ((Guid)i!["id"]!, (string)i["change"]!))], (string)body["nextToken"]!, (bool)body["hasMore"]!, body);
    }

    /// <summary>
    /// Waits until everything written so far is behind the feed's horizon: other tests' transactions run on the same
    /// server and hold it back.
    /// </summary>
    private async Task SettleAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var current = new NpgsqlCommand("SELECT pg_current_xact_id()::text::bigint", connection);
        var xid = (long)(await current.ExecuteScalarAsync(Ct))!;
        await using var horizon = new NpgsqlCommand("SELECT pg_snapshot_xmin(pg_current_snapshot())::text::bigint", connection);
        for (var i = 0; i < 600; i++)
        {
            if ((long)(await horizon.ExecuteScalarAsync(Ct))! > xid)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail("Another transaction stays open.");
    }

    private string ConnectionString =>
        _host.Api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string query) =>
        client.GetAsync(new Uri($"/api/v1/changes{query}", UriKind.Relative), Ct);

    private static string WithoutEtag(JsonNode view)
    {
        var copy = view.DeepClone().AsObject();
        copy.Remove("etag");
        return copy.ToJsonString();
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        return (id, await _host.SignedInClientAsync(email));
    }

    private static async Task AssertStatusAsync(HttpStatusCode expected, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }
}
