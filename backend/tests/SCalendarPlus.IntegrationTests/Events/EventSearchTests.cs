using System.Net;
using System.Text.Json.Nodes;
using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;

namespace SCalendarPlus.IntegrationTests.Events;

/// <summary>
/// Full-text search, the category list and the personal category filter (roadmap M7). Olga owns the group calendar,
/// Vic is a viewer (<c>read</c>), Fred has a <c>free_busy</c> grant, Eve is outside.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EventSearchTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _vic = null!;
    private HttpClient _fred = null!;
    private HttpClient _eve = null!;
    private Guid _fredId;
    private Guid _eveId;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_, _olga) = await PersonAsync("olga");
        var lions = await _olga.CreateGroupAsync();
        (var vicId, _vic) = await PersonAsync("vic");
        await _host.AddMemberAsync(lions, vicId, GroupRole.Viewer);
        (_fredId, _fred) = await PersonAsync("fred");
        (_eveId, _eve) = await PersonAsync("eve");
        var friends = await _eve.CreateGroupAsync("Friends");
        await _host.AddMemberAsync(friends, (Guid)(await MeAsync(_olga))["id"]!, GroupRole.Member); // so Olga may name Eve
        await _host.AddMemberAsync(friends, _fredId, GroupRole.Member);
        _club = await _olga.CreateCalendarAsync("Club", lions);
        await _host.GrantAsync(_club, _fredId, CalendarLevel.FreeBusy);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("sommer")]
    [InlineData("SOMMERFEST")]
    [InlineData("hauptstrasse")]
    [InlineData("grillhutte bring")]
    [InlineData("getranke")]
    [InlineData("\"sommer' & !")]
    public async Task Words_match_as_prefixes_ignoring_case_and_accents(string query)
    {
        var id = await _olga.CreateEventIdAsync(Event("Sommerfest", description: "Bring Getränke", location: "Grillhütte, Hauptstraße 3"));
        await _olga.CreateEventIdAsync(Event("Training"));

        Assert.Equal([id], Ids(await SearchAsync(_vic, query)));
    }

    [Theory]
    [InlineData("fest")] // not a prefix
    [InlineData("sommer training")] // every word must match
    [InlineData("!!")]
    [InlineData("'':* | training")]
    public async Task Other_queries_do_not_match(string query)
    {
        await _olga.CreateEventIdAsync(Event("Sommerfest"));

        Assert.Empty(Ids(await SearchAsync(_vic, query)));
    }

    [Theory]
    [InlineData("q=a")]
    [InlineData("q=%20%20")]
    [InlineData("")]
    [InlineData("q=abc&limit=0")]
    [InlineData("q=abc&limit=101")]
    public async Task Invalid_queries_are_refused(string query)
    {
        using var response = await _vic.GetAsync(new Uri("/api/v1/events/search?" + query, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Search_and_categories_never_reveal_events_below_read()
    {
        var open = await _olga.CreateEventIdAsync(Event("Secret picnic", categories: "fun"));
        var busy = await _olga.CreateEventIdAsync(Event("Secret budget", categories: "board"));
        var hidden = await _olga.CreateEventIdAsync(Event("Secret surprise", categories: "gift"));
        await _olga.SetOverridesAsync(busy, EventApi.Everyone("free_busy"));
        await _olga.SetOverridesAsync(hidden, EventApi.Everyone("none"));

        Assert.Equal(new[] { open, busy, hidden }.Order(), Ids(await SearchAsync(_olga, "secret")).Order());
        Assert.Equal(["board", "fun", "gift"], await CategoriesAsync(_olga));

        // Vic reads only the first; the others do not even show up as "more results".
        var vic = await SearchAsync(_vic, "secret", limit: 1);
        Assert.Equal([open], Ids(vic));
        Assert.False((bool)vic["truncated"]!);
        Assert.Equal(["fun"], await CategoriesAsync(_vic));

        // free_busy on the calendar: nothing, until one event is shared with them.
        Assert.Empty(Ids(await SearchAsync(_fred, "secret")));
        Assert.Empty(await CategoriesAsync(_fred));
        await _olga.SetOverridesAsync(open, EventApi.User(_fredId, "read"), EventApi.User(_eveId, "read"));
        Assert.Equal([open], Ids(await SearchAsync(_fred, "secret")));
        Assert.Equal(["fun"], await CategoriesAsync(_fred));

        // Eve sees no calendar, only the event shared with her.
        var eve = await SearchAsync(_eve, "secret");
        Assert.Equal([open], Ids(eve));
        Assert.True((bool)eve["items"]![0]!["sharedWithMe"]!);
        Assert.Equal(["fun"], await CategoriesAsync(_eve));
    }

    [Fact]
    public async Task Upcoming_events_come_first_then_past_ones_and_the_limit_truncates()
    {
        var past = await _olga.CreateEventIdAsync(Event("Match past", days: -10));
        var older = await _olga.CreateEventIdAsync(Event("Match older", days: -20));
        var later = await _olga.CreateEventIdAsync(Event("Match later", days: 20));
        var next = await _olga.CreateEventIdAsync(Event("Match next", days: 10));
        var deleted = await _olga.CreateEventIdAsync(Event("Match deleted", days: 5));
        using (var delete = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{deleted}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.Equal([next, later, past, older], Ids(await SearchAsync(_vic, "match")));
        var cut = await SearchAsync(_vic, "match", limit: 2);
        Assert.Equal([next, later], Ids(cut));
        Assert.True((bool)cut["truncated"]!);
    }

    [Fact]
    public async Task A_series_is_found_once_as_its_next_occurrence_or_as_the_matching_one()
    {
        // Daily from 5 days ago (noon UTC), 30 times; the occurrence in 10 days gets its own title.
        var id = await _olga.CreateEventIdAsync(Event("Standup", days: -5, rrule: "FREQ=DAILY;COUNT=30"));
        var changed = InstantPattern.General.Format(Noon(10));
        using (var patch = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}/occurrences/{changed}", new { title = "Retrospective" }, "*"))
        {
            Assert.True(patch.StatusCode == HttpStatusCode.OK, await patch.Content.ReadAsStringAsync(Ct));
        }

        var standup = Assert.Single((await SearchAsync(_vic, "standup"))["items"]!.AsArray())!;
        Assert.Equal(id, (Guid)standup["id"]!);
        Assert.InRange((DateTimeOffset)standup["end"]!["utc"]!, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1).AddHours(2));

        var retro = Assert.Single((await SearchAsync(_vic, "retro"))["items"]!.AsArray())!;
        Assert.Equal(changed, (string?)retro["recurrenceId"]);
        Assert.Equal("Retrospective", (string?)retro["title"]);

        // Over: its last occurrence.
        await _olga.CreateEventIdAsync(Event("Course", days: -30, rrule: "FREQ=DAILY;COUNT=3"));
        var course = Assert.Single((await SearchAsync(_vic, "course"))["items"]!.AsArray())!;
        Assert.Equal(InstantPattern.General.Format(Noon(-28)), (string?)course["recurrenceId"]);
    }

    [Fact]
    public async Task Categories_are_listed_once_ignoring_case()
    {
        await _olga.CreateEventIdAsync(Event("A", categories: ["Sport", "Youth"]));
        await _olga.CreateEventIdAsync(Event("B", categories: ["sport"]));

        Assert.Equal(["Sport", "Youth"], await CategoriesAsync(_vic));
    }

    [Fact]
    public async Task The_category_filter_is_stored_per_user()
    {
        using var get = await _vic.SendJsonAsync(HttpMethod.Get, "/api/v1/me/event-filter");
        Assert.Empty((await get.JsonAsync())["categories"]!.AsArray());
        var etag = get.Headers.ETag!.Tag;

        using var missing = await _vic.SendJsonAsync(HttpMethod.Put, "/api/v1/me/event-filter", new { categories = (string[])["sport"] });
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        using var put = await _vic.SendJsonAsync(HttpMethod.Put, "/api/v1/me/event-filter", new { categories = (string[])[" sport ", "Sport", "youth"] }, etag);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(["sport", "youth"], Strings((await put.JsonAsync())["categories"]!));
        using var stale = await _vic.SendJsonAsync(HttpMethod.Put, "/api/v1/me/event-filter", new { categories = (string[])[] }, etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var tooLong = await _vic.SendJsonAsync(HttpMethod.Put, "/api/v1/me/event-filter", new { categories = (string[])[new string('x', 51)] }, "*");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        using var again = await _vic.SendJsonAsync(HttpMethod.Get, "/api/v1/me/event-filter");
        Assert.Equal(["sport", "youth"], Strings((await again.JsonAsync())["categories"]!));
        using var olga = await _olga.SendJsonAsync(HttpMethod.Get, "/api/v1/me/event-filter");
        Assert.Empty((await olga.JsonAsync())["categories"]!.AsArray());
    }

    private static Instant Noon(int days) => SystemClock.Instance.GetCurrentInstant().InUtc().Date.PlusDays(days).At(new LocalTime(12, 0)).InUtc().ToInstant();

    private object Event(string title, string? description = null, string? location = null, int days = 3, string? rrule = null, params string[] categories) => new
    {
        calendarId = _club,
        title,
        description,
        location,
        categories,
        start = new { dateTime = LocalDateTimePattern.ExtendedIso.Format(Noon(days).InUtc().LocalDateTime), timeZone = "UTC" },
        end = new { dateTime = LocalDateTimePattern.ExtendedIso.Format(Noon(days).InUtc().LocalDateTime.PlusHours(1)) },
        recurrence = rrule is null ? null : new { rrule },
    };

    private static IEnumerable<Guid> Ids(JsonNode result) => result["items"]!.AsArray().Select(i => (Guid)i!["id"]!);

    private static IEnumerable<string?> Strings(JsonNode array) => array.AsArray().Select(v => (string?)v);

    private static async Task<JsonNode> MeAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Get, "/api/v1/me");
        return await response.JsonAsync();
    }

    private static async Task<JsonNode> SearchAsync(HttpClient client, string query, int limit = 25)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/events/search?q={Uri.EscapeDataString(query)}&limit={limit}", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private static async Task<IEnumerable<string?>> CategoriesAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Get, "/api/v1/events/categories");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Strings((await response.JsonAsync())["items"]!);
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }
}
