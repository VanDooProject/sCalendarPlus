using System.Net;
using System.Text.Json.Nodes;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Events;

/// <summary>
/// <c>POST /availability</c> (roadmap M8): Mia asks when Olga and the group Lions are busy in the week of 2 Nov 2026.
/// Mia sees Olga's calendar "Work" at <c>free_busy</c> and not her "Secret"; Lions is their common group.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class AvailabilityTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private Guid _olgaId;
    private Guid _miaId;
    private Guid _lions;
    private Guid _work;
    private Guid _secret;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_olgaId, _olga) = await PersonAsync("olga");
        (_miaId, _mia) = await PersonAsync("mia");
        _lions = await _olga.CreateGroupAsync("Lions");
        await _host.AddMemberAsync(_lions, _miaId, GroupRole.Member);
        _work = await _olga.CreateCalendarAsync("Work");
        _secret = await _olga.CreateCalendarAsync("Secret");
        _club = await _olga.CreateCalendarAsync("Club", _lions);
        await _host.GrantAsync(_work, _miaId, CalendarLevel.FreeBusy);
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _mia.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Busy_times_are_merged_and_hold_no_event_data()
    {
        await TimedAsync(_work, "Dentist", "09:00", "10:00");
        await TimedAsync(_work, "Call", "09:30", "11:00");
        await TimedAsync(_work, "Next", "11:00", "11:30");
        await TimedAsync(_work, "Later", "15:00", "16:00");
        await TimedAsync(_work, "Free", "17:00", "18:00", transparency: "transparent");

        var body = await AskAsync(_mia, User(_olgaId));

        var item = Assert.Single(body["items"]!.AsArray())!;
        Assert.Equal(["2026-11-02T08:00/2026-11-02T10:30", "2026-11-02T14:00/2026-11-02T15:00"], Blocks(item));
        Assert.True((bool)item["known"]!);
        Assert.DoesNotContain("Dentist", body.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_work.ToString(), body.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_events_the_reader_may_see_count()
    {
        await TimedAsync(_secret, "Interview", "09:00", "10:00");
        var hidden = await TimedAsync(_work, "Surprise", "12:00", "13:00");
        await _olga.SetOverridesAsync(hidden, EventApi.Everyone("none"));
        var shared = await TimedAsync(_secret, "Lunch with Mia", "14:00", "15:00");
        await _olga.SetOverridesAsync(shared, EventApi.User(_miaId, "read"));

        Assert.Equal(["2026-11-02T13:00/2026-11-02T14:00"], Blocks((await AskAsync(_mia, User(_olgaId)))["items"]![0]!));
        Assert.Equal(3, Blocks((await AskAsync(_olga, User(_olgaId)))["items"]![0]!).Count);
    }

    [Fact]
    public async Task People_whose_calendars_are_out_of_sight_are_unknown_like_ids_that_do_not_exist()
    {
        var (noraId, nora) = await PersonAsync("nora");
        using var _ = nora;
        await TimedAsync(await nora.CreateCalendarAsync("Private"), "Hidden", "09:00", "10:00", client: nora);

        var items = (await AskAsync(_mia, User(noraId), User(Guid.NewGuid()), Group(Guid.NewGuid())))["items"]!.AsArray();

        Assert.All(items, i => Assert.False((bool)i!["known"]!));
        Assert.All(items, i => Assert.Empty(Blocks(i!)));
        Assert.False((bool)(await AskAsync(nora, Group(_lions)))["items"]![0]!["known"]!);
    }

    [Fact]
    public async Task Group_calendars_count_for_the_group()
    {
        await TimedAsync(_club, "Training", "18:00", "20:00");

        var items = (await AskAsync(_mia, Group(_lions), User(_olgaId)))["items"]!.AsArray();

        Assert.Equal(["2026-11-02T17:00/2026-11-02T19:00"], Blocks(items[0]!));
        Assert.Empty(Blocks(items[1]!));
        Assert.True((bool)items[1]!["known"]!);
    }

    [Fact]
    public async Task Series_all_day_events_and_the_window_edges()
    {
        await _olga.CreateEventIdAsync(new
        {
            calendarId = _work,
            title = "Daily",
            start = new { dateTime = "2026-10-26T23:00:00", timeZone = "UTC" },
            end = new { dateTime = "2026-10-27T01:00:00" },
            recurrence = new { rrule = "FREQ=WEEKLY" },
        });
        await _olga.CreateEventIdAsync(EventApi.AllDay(_work, start: "2026-11-04", end: "2026-11-05"));

        var body = await SendAsync(_mia, new { principals = new[] { User(_olgaId) }, from = "2026-11-03T00:00:00Z", to = "2026-11-09T23:30:00Z", timeZone = "Europe/Berlin" });

        Assert.Equal(
            ["2026-11-03T00:00/2026-11-03T01:00", "2026-11-03T23:00/2026-11-04T23:00", "2026-11-09T23:00/2026-11-09T23:30"],
            Blocks(body["items"]![0]!));
    }

    [Fact]
    public async Task Cancelled_events_are_free_for_readers_and_stay_busy_for_free_busy()
    {
        var id = await TimedAsync(_work, "Off", "09:00", "10:00");
        using (var response = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}", new { status = "cancelled" }, "*"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Empty(Blocks((await AskAsync(_olga, User(_olgaId)))["items"]![0]!));
        Assert.Single(Blocks((await AskAsync(_mia, User(_olgaId)))["items"]![0]!));
    }

    [Theory]
    [InlineData("everyone", 1, "2026-11-08T00:00:00Z")]
    [InlineData("user", 0, "2026-11-08T00:00:00Z")]
    [InlineData("user", 201, "2026-11-08T00:00:00Z")]
    [InlineData("user", 1, "2027-01-08T00:00:00Z")]
    [InlineData("user", 1, "2026-10-08T00:00:00Z")]
    public async Task Invalid_requests_are_refused(string type, int count, string to)
    {
        var principals = Enumerable.Range(0, count).Select(_ => new { type, id = Guid.NewGuid() }).ToArray();
        using var response = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/availability", new { principals, from = "2026-11-01T00:00:00Z", to });
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    private static object User(Guid id) => new { type = "user", id };

    private static object Group(Guid id) => new { type = "group", id };

    private Task<Guid> TimedAsync(Guid calendar, string title, string start, string end, string? transparency = null, HttpClient? client = null) =>
        (client ?? _olga).CreateEventIdAsync(EventApi.Timed(calendar, title, $"2026-11-02T{start}:00", $"2026-11-02T{end}:00", transparency: transparency));

    private static Task<JsonNode> AskAsync(HttpClient client, params object[] principals) =>
        SendAsync(client, new { principals, from = "2026-11-02T00:00:00Z", to = "2026-11-09T00:00:00Z", timeZone = "Europe/Berlin" });

    private static async Task<JsonNode> SendAsync(HttpClient client, object body)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/availability", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private static List<string> Blocks(JsonNode item) =>
        [.. item["busy"]!.AsArray().Select(b => $"{Utc(b!["start"]!)}/{Utc(b["end"]!)}")];

    private static string Utc(JsonNode value) => ((DateTimeOffset)value).UtcDateTime.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        return (id, await _host.SignedInClientAsync(email));
    }
}
