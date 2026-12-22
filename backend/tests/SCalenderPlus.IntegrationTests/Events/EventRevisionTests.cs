using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Events;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Events;

/// <summary>Event revisions and restore (roadmap M8). Who may use them is in the authorization matrix.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EventRevisionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string[] _exdates = ["2026-11-23T18:00:00"];

    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private Guid _olgaId;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await StartAsync(null);

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Restoring_brings_the_content_back_as_a_new_revision_with_an_audit_entry()
    {
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar, "Original"));
        Assert.Empty((await RevisionsAsync(id)).Items);
        await PatchAsync(id, new { title = "Renamed", coverTitle = "Taken", description = "Bring keys", color = "#112233" });
        await PatchAsync(id, new { start = new { date = "2026-12-01" }, end = new { date = "2026-12-03" } });

        var (items, body) = await RevisionsAsync(id);
        Assert.Equal([3, 2, 1], items.Select(r => (int)r["revision"]!));
        Assert.Equal(["Renamed", "Renamed", "Original"], items.Select(r => (string)r["title"]!));
        Assert.Equal(["Taken", "Taken", null], items.Select(r => (string?)r["coverTitle"]));
        Assert.Equal([true, false, false], items.Select(r => (bool)r["allDay"]!));
        Assert.All(items, r => Assert.Equal((_olgaId, "olga"), ((Guid)r["changedBy"]!["id"]!, (string?)r["changedBy"]!["displayName"])));
        Assert.False((bool)body["deleted"]!);

        var restored = await RestoreAsync(id, 1);

        Assert.Equal("Original", (string?)restored["title"]);
        Assert.Null(restored["coverTitle"]);
        Assert.Null(restored["description"]);
        Assert.Null(restored["color"]);
        Assert.Equal("2026-11-02T18:00:00", (string?)restored["start"]!["dateTime"]);
        Assert.Equal("2026-11-02T17:00:00+00:00", (string?)restored["start"]!["utc"]);
        Assert.Equal(restored.ToJsonString(), (await _olga.GetEventAsync(id)).Body.ToJsonString());
        var newest = (await RevisionsAsync(id)).Items[0];
        Assert.Equal((4, 1, "Original"), ((int)newest["revision"]!, (int)newest["restoredFrom"]!, (string)newest["title"]!));
        var audit = (await _host.AuditEventsAsync("event", id))[^1];
        Assert.Equal("event.restored", audit.Action);
        Assert.Contains("\"revision\":1", audit.After!.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(CalendarChangeKind.Upsert, (await _host.ChangesAsync(_calendar))[^1].Change);

        // Again: nothing to do, no further revision.
        await RestoreAsync(id, 1);
        Assert.Equal(4, (await RevisionsAsync(id)).Items.Count);
    }

    [Fact]
    public async Task A_deleted_event_comes_back_with_its_permissions()
    {
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar));
        await _olga.SetOverridesAsync(id, EventApi.Everyone("none"));
        await DeleteAsync(id);

        var (items, body) = await RevisionsAsync(id);
        Assert.True((bool)body["deleted"]!);
        Assert.Equal(1, (int)Assert.Single(items)["revision"]!);

        await RestoreAsync(id, 1);

        var (found, _) = await _olga.GetEventAsync(id);
        Assert.Equal("Board meeting", (string?)found["title"]);
        Assert.True((bool)found["hasOverrides"]!);
        Assert.Single(await _host.StoredOverridesAsync(id));
    }

    [Fact]
    public async Task A_deleted_event_stays_deleted_while_its_uid_is_in_use()
    {
        object WithUid() => new { calendarId = _calendar, title = "Import", uid = "a@example.org", start = new { date = "2026-11-02" }, end = new { date = "2026-11-03" } };
        var id = await _olga.CreateEventIdAsync(WithUid());
        await DeleteAsync(id);
        await _olga.CreateEventIdAsync(WithUid());

        using var response = await SendRestoreAsync(id, 1);

        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.Conflict, ErrorCodes.UidConflict);
    }

    [Fact]
    public async Task A_series_is_restored_with_its_exceptions()
    {
        var id = await _olga.CreateEventIdAsync(new
        {
            calendarId = _calendar,
            title = "Training",
            start = new { dateTime = "2026-11-02T18:00:00", timeZone = "Europe/Berlin" },
            end = new { dateTime = "2026-11-02T19:30:00" },
            recurrence = new { rrule = "FREQ=WEEKLY;COUNT=6", exdates = _exdates },
        });
        await AssertOkAsync(_olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}/occurrences/2026-11-09T17:00:00Z", new { title = "Friendly", coverTitle = "Away", start = new { dateTime = "2026-11-10T18:00:00" }, end = new { dateTime = "2026-11-10T20:00:00" } }, "*"));
        await AssertOkAsync(_olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{id}/occurrences/2026-11-16T17:00:00Z", ifMatch: "*"));
        var before = (await _olga.GetEventAsync(id)).Body;
        await PatchAsync(id, new { recurrence = (object?)null });
        Assert.Null((await _olga.GetEventAsync(id)).Body["recurrence"]);

        var restored = await RestoreAsync(id, 3);

        Assert.Equal(before["recurrence"]!.ToJsonString(), restored["recurrence"]!.ToJsonString());
        Assert.Equal(before["exceptions"]!.ToJsonString(), restored["exceptions"]!.ToJsonString());
        Assert.Equal(2, restored["exceptions"]!.AsArray().Count);

        // Over existing exceptions with the same keys: revision 2 has only the moved one.
        Assert.Single((await RestoreAsync(id, 2))["exceptions"]!.AsArray());
    }

    [Fact]
    public async Task Unknown_revisions_stale_etags_and_events_out_of_sight_are_refused()
    {
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar));
        await PatchAsync(id, new { title = "Changed" });

        using var unknown = await SendRestoreAsync(id, 9);
        await ProblemResponse.AssertProblemAsync(unknown, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        using var stale = await SendRestoreAsync(id, 1, "\"stale\"");
        await ProblemResponse.AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, ErrorCodes.PreconditionFailed);
        using var none = await SendRestoreAsync(id, 1, null);
        await ProblemResponse.AssertProblemAsync(none, HttpStatusCode.PreconditionRequired, ErrorCodes.PreconditionRequired);

        // The ETag of the revisions works for a deleted event, whose own GET is a 404.
        await DeleteAsync(id);
        using var revisions = await _olga.GetAsync(new Uri($"/api/v1/events/{id}/revisions", UriKind.Relative), Ct);
        using var restored = await SendRestoreAsync(id, 1, revisions.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }

    [Fact]
    public async Task Concurrent_changes_never_fail_on_the_revision_number()
    {
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}", new { title = $"Title {i}" }, "*")));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.PreconditionFailed, $"{r.StatusCode}"));
        var changed = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(Enumerable.Range(1, changed + 1).Reverse(), (await RevisionsAsync(id)).Items.Select(r => (int)r["revision"]!));
    }

    [Fact]
    public async Task Only_the_newest_hundred_revisions_are_kept()
    {
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar));
        await PatchAsync(id, new { title = "Changed" });
        await _host.ExecuteSqlAsync($"INSERT INTO event_revisions (event_id, revision, snapshot, actor_kind, created_at) SELECT event_id, n, snapshot, 0, created_at FROM event_revisions, generate_series(3, 100) n WHERE event_id = {id} AND revision = 2");

        await PatchAsync(id, new { title = "One more" });

        var numbers = await _host.QueryAsync(db => db.EventRevisions.Where(r => r.EventId == id).OrderBy(r => r.Revision).Select(r => r.Revision).ToListAsync(Ct));
        Assert.Equal(Enumerable.Range(2, 100), numbers);
    }

    [Fact]
    public async Task The_free_plan_lists_revisions_but_does_not_restore_them()
    {
        await DisposeAsync();
        await StartAsync(settings =>
        {
            settings["Billing:Provider"] = "stripe";
            settings["Plans:TrialDays"] = "0";
        });
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_calendar));
        await PatchAsync(id, new { title = "Changed" });

        Assert.Equal(2, (await RevisionsAsync(id)).Items.Count);
        using var response = await SendRestoreAsync(id, 1);

        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
        Assert.Equal("event_restore", (string?)problem["feature"]);
    }

    private async Task StartAsync(Action<Dictionary<string, string?>>? configure)
    {
        _host = await ApiTestHost.StartAsync(postgres, configure);
        var email = ApiTestHost.UniqueEmail("olga");
        _olgaId = await _host.CreateUserAsync(email, displayName: "olga");
        _olga = await _host.SignedInClientAsync(email);
        _calendar = await _olga.CreateCalendarAsync("Private");
    }

    private Task PatchAsync(Guid id, object body) => AssertOkAsync(_olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}", body, "*"));

    private Task DeleteAsync(Guid id) => AssertOkAsync(_olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{id}", ifMatch: "*"));

    private Task<HttpResponseMessage> SendRestoreAsync(Guid id, int revision, string? ifMatch = "*") =>
        _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{id}/revisions/{revision}/restore", ifMatch: ifMatch);

    private async Task<JsonNode> RestoreAsync(Guid id, int revision)
    {
        using var response = await SendRestoreAsync(id, revision);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task<(IReadOnlyList<JsonNode> Items, JsonNode Body)> RevisionsAsync(Guid id)
    {
        using var response = await _olga.GetAsync(new Uri($"/api/v1/events/{id}/revisions", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return ([.. body["items"]!.AsArray().Select(i => i!)], body);
    }

    private static async Task AssertOkAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }
}
