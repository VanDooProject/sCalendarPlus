using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Infrastructure.Jobs;
using SCalenderPlus.Infrastructure.Retention;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Calendars;

/// <summary>
/// ICS subscriptions (ical-caldav.md §2, api.md "ICS subscriptions") with a fake external server. Setup: Olga owns the
/// group "Lions" and its calendar "Club" (Europe/Berlin); Ada is an admin of the group.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class IcsSubscriptionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Url = "https://calendar.example.org/private-secret/basic.ics";

    private readonly List<HttpClient> _clients = [];
    private readonly FakeFetcher _fetcher = new();
    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _ada = null!;
    private Guid _adaId;
    private Guid _lions;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync();
        (_, _olga) = await PersonAsync("olga");
        _lions = await _olga.CreateGroupAsync();
        (_adaId, _ada) = await PersonAsync("ada");
        await _host.AddMemberAsync(_lions, _adaId, GroupRole.Admin);
        _club = await _olga.CreateCalendarAsync("Club", _lions);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Previews_subscribes_and_keeps_events_up_to_date()
    {
        _fetcher.Serve(Event("a", "Training"), Event("b", "Match"));
        using var preview = await _olga.PostAsJsonAsync($"/api/v1/calendars/{_club}/ics-subscriptions/preview", new { url = Url }, Ct);
        Assert.Equal(2, (int)(await preview.JsonAsync())["counts"]!["created"]!);
        Assert.Empty(await EventsAsync());

        var created = await SubscribeAsync(_olga);
        Assert.Equal(("calendar.example.org", "calendar.example.org", 60, true), ((string)created["name"]!, (string)created["host"]!, (int)created["intervalMinutes"]!, (bool)created["enabled"]!));
        Assert.DoesNotContain("private-secret", created.ToJsonString(), StringComparison.Ordinal);
        var id = (Guid)created["id"]!;
        Assert.Equal(1, await QueuedAsync(id)); // the first sync waits for the worker

        await SyncAsync(id);
        Assert.Equal(["Match", "Training"], (await EventsAsync()).Select(e => e.Title).Order(StringComparer.Ordinal));
        var listed = await ListedAsync();
        Assert.Equal((2, null), ((int)listed["eventCount"]!, (string?)listed["lastError"]));
        Assert.NotNull(listed["lastSuccessAt"]);

        // Changed, new and cancelled there; a second identical run writes nothing.
        _fetcher.Serve(Event("a", "Training moved", "20271202"), Event("b", "Match", "20271201", "STATUS:CANCELLED"), Event("c", "Party"));
        await SyncAsync(id);
        var events = (await EventsAsync()).ToDictionary(e => e.Uid);
        Assert.Equal(("Training moved", new LocalDate(2027, 12, 2), 1), (events["a"].Title, events["a"].StartDate!.Value, events["a"].Sequence));
        Assert.Equal(EventStatus.Cancelled, events["b"].Status);
        Assert.Equal("Party", events["c"].Title);
        var changes = (await _host.ChangesAsync(_club)).Count;
        await SyncAsync(id);
        Assert.Equal(changes, (await _host.ChangesAsync(_club)).Count);

        var audit = await _host.AuditEventsAsync("calendar", _club);
        Assert.Contains(audit, a => a.Action == IcsSubscriptionAuditActions.Created);
        Assert.DoesNotContain(audit, a => (a.After ?? string.Empty).Contains("private-secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_series_takes_over_changed_occurrences()
    {
        string[] series = ["BEGIN:VEVENT", "UID:s", "SUMMARY:Series", "DTSTART;TZID=Europe/Berlin:20271201T180000", "DTEND;TZID=Europe/Berlin:20271201T190000", "RRULE:FREQ=WEEKLY;COUNT=5", "END:VEVENT"];
        string[] Occurrence(string title, string start) => ["BEGIN:VEVENT", "UID:s", "RECURRENCE-ID;TZID=Europe/Berlin:20271208T180000", "SUMMARY:" + title, "DTSTART;TZID=Europe/Berlin:" + start, "DURATION:PT1H", "END:VEVENT"];
        _fetcher.Serve(series, Occurrence("Special", "20271208T200000"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);
        var stored = Assert.Single(await EventsAsync());
        Assert.Equal("Special", Assert.Single(stored.Exceptions).Title);

        _fetcher.Serve(series, Occurrence("Other", "20271208T210000"));
        await SyncAsync(id);

        var updated = Assert.Single(await EventsAsync());
        Assert.Equal(stored.Id, updated.Id);
        var exception = Assert.Single(updated.Exceptions);
        Assert.Equal(("Other", new LocalDateTime(2027, 12, 8, 21, 0)), (exception.Title, exception.StartLocal!.Value));
    }

    [Fact]
    public async Task An_event_deleted_here_does_not_come_back_after_the_cleanup()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);
        var imported = Assert.Single(await EventsAsync()).Id;
        await _host.ExecuteSqlAsync($"UPDATE events SET deleted_at = now() - interval '91 days', locally_modified_at = now() - interval '91 days' WHERE id = {imported}");

        Assert.Equal(0, await CleanUpAsync());
        _fetcher.Serve(Event("a", "A changed"));
        await SyncAsync(id);
        Assert.Empty(await EventsAsync());

        using var request = Request(HttpMethod.Delete, $"/api/v1/ics-subscriptions/{id}");
        using var removed = await _olga.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(1, await CleanUpAsync());

        Task<int> CleanUpAsync() => _host.QueryAsync(async db =>
            (await new RetentionService(db, Options.Create(new RetentionOptions()), SystemClock.Instance, NullLogger<RetentionService>.Instance).RunAsync(Ct)).DeletedEvents);
    }

    [Fact]
    public async Task A_sync_that_starts_while_its_creator_is_removed_writes_nothing()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_ada))["id"]!;
        await using var blocker = await _host.BlockAsync("LOCK TABLE audit_events IN SHARE MODE"); // stops the removal just before its commit
        using var request = Request(HttpMethod.Delete, $"/api/v1/groups/{_lions}/members/{_adaId}");
        var removing = _olga.SendAsync(request, Ct);
        await _host.WaitForLockWaitsAsync(1);
        var syncing = SyncAsync(id);
        await _host.WaitForLockWaitsAsync(2);
        await blocker.CommitAsync();

        using var removed = await removing;
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await syncing;
        Assert.Empty(await EventsAsync());
        var listed = await ListedAsync();
        Assert.Equal((false, IcsSyncErrors.CreatorLostAccess), ((bool)listed["enabled"]!, (string?)listed["lastError"]));
    }

    [Fact]
    public async Task Events_edited_or_deleted_here_are_left_alone()
    {
        _fetcher.Serve(Event("a", "A"), Event("b", "B"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);
        var events = (await EventsAsync()).ToDictionary(e => e.Uid, e => e.Id);
        using var patch = Request(HttpMethod.Patch, $"/api/v1/events/{events["a"]}", new { title = "Mine" });
        using var patched = await _ada.SendAsync(patch, Ct);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        using var delete = Request(HttpMethod.Delete, $"/api/v1/events/{events["b"]}");
        using var deleted = await _ada.SendAsync(delete, Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        _fetcher.Serve(Event("a", "Theirs"), Event("b", "Theirs"));
        await SyncAsync(id);
        Assert.Equal("Mine", Assert.Single(await EventsAsync()).Title);

        // Unsubscribing keeps what was edited here.
        using var removed = await _olga.DeleteAsync(new Uri($"/api/v1/ics-subscriptions/{id}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Null(Assert.Single(await EventsAsync()).IcsSubscriptionId);
    }

    [Fact]
    public async Task Revisions_begin_with_the_first_change_made_here()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);
        _fetcher.Serve(Event("a", "A2"));
        await SyncAsync(id);
        var ev = Assert.Single(await EventsAsync()).Id;
        Assert.Empty(await RevisionsAsync(ev));

        using var patch = Request(HttpMethod.Patch, $"/api/v1/events/{ev}", new { title = "Mine" });
        using var patched = await _ada.SendAsync(patch, Ct);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);

        Assert.Equal([("A2", null), ("Mine", "ada")], await RevisionsAsync(ev));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Unsubscribing_removes_the_events_unless_they_are_kept(bool keep, int left)
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);

        using var removed = await _olga.DeleteAsync(new Uri($"/api/v1/ics-subscriptions/{id}?keepEvents={(keep ? "true" : "false")}", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(left, (await EventsAsync()).Count);
        await SyncAsync(id); // a job still queued does nothing
        Assert.Equal(left, (await EventsAsync()).Count);
    }

    [Fact]
    public async Task Missing_events_are_cancelled_the_second_time_and_come_back()
    {
        _fetcher.Serve(Event("a", "A"), Event("b", "B"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);

        _fetcher.Serve(Event("a", "A"));
        await SyncAsync(id);
        Assert.All(await EventsAsync(), e => Assert.Equal(EventStatus.Confirmed, e.Status));
        await SyncAsync(id); // unchanged content, but an event is missing: looked at again, without conditional headers
        Assert.Null(_fetcher.LastETag);
        Assert.Equal(EventStatus.Cancelled, (await EventsAsync()).Single(e => e.Uid == "b").Status);

        _fetcher.Serve(Event("a", "A"), Event("b", "B"));
        await SyncAsync(id);
        var back = (await EventsAsync()).Single(e => e.Uid == "b");
        Assert.Equal((EventStatus.Confirmed, 0), (back.Status, back.MissedSyncs));
    }

    [Fact]
    public async Task Failures_slow_down_then_pause_and_resuming_starts_again()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await SyncAsync(id);
        _fetcher.Fail(IcsSyncErrors.NotFound);

        await SyncAsync(id);
        await SyncAsync(id);
        var stored = await StoredAsync(id);
        Assert.Equal((2, IcsSyncErrors.NotFound, true), (stored.ConsecutiveFailures, stored.LastError, stored.Enabled));
        Assert.InRange(stored.NextRunAt - stored.LastRunAt!.Value, Duration.FromMinutes(120), Duration.FromMinutes(127));

        _clock.Advance(Duration.FromDays(4));
        for (var i = 0; i < 3; i++)
        {
            await SyncAsync(id);
        }

        Assert.False((await StoredAsync(id)).Enabled);
        Assert.Single(await EventsAsync()); // failures never remove events
        using var paused = await _olga.PostAsync(new Uri($"/api/v1/ics-subscriptions/{id}/sync", UriKind.Relative), null, Ct);
        await ProblemResponse.AssertProblemAsync(paused, HttpStatusCode.Conflict, "conflict");

        _fetcher.Serve(Event("a", "Back"));
        using var request = Request(HttpMethod.Patch, $"/api/v1/ics-subscriptions/{id}", new { enabled = true });
        using var resumed = await _ada.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        await SyncAsync(id);
        stored = await StoredAsync(id);
        Assert.Equal((0, null, _adaId), (stored.ConsecutiveFailures, stored.LastError, stored.CreatedBy));
        Assert.Equal("Back", Assert.Single(await EventsAsync()).Title);
    }

    [Fact]
    public async Task Pauses_when_its_creator_can_no_longer_manage_the_calendar()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_ada))["id"]!;
        await _host.ExecuteSqlAsync($"DELETE FROM group_members WHERE group_id = {_lions} AND user_id = {_adaId}");

        await SyncAsync(id);

        var stored = await StoredAsync(id);
        Assert.Equal((false, IcsSyncErrors.CreatorLostAccess), (stored.Enabled, stored.LastError));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task Frozen_calendars_wait_and_refuse_new_subscriptions()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await _host.ExecuteSqlAsync($"UPDATE calendars SET frozen_at = now() WHERE id = {_club}");

        await SyncAsync(id);

        var stored = await StoredAsync(id);
        Assert.Equal((true, 0, IcsSyncErrors.CalendarFrozen), (stored.Enabled, stored.ConsecutiveFailures, stored.LastError));
        Assert.Empty(await EventsAsync());
        using var refused = await PostAsync(_olga, new { url = Url + "?2" });
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Conflict, "calendar_frozen");
    }

    [Fact]
    public async Task Due_subscriptions_are_queued_once()
    {
        _fetcher.Serve(Event("a", "A"));
        var id = (Guid)(await SubscribeAsync(_olga))["id"]!;
        await _host.QueryAsync(db => db.Set<Job>().ExecuteDeleteAsync(Ct));
        Assert.Equal(0, await EnqueueDueAsync());

        _clock.Advance(Duration.FromMinutes(61));
        Assert.Equal(1, await EnqueueDueAsync());
        Assert.Equal(0, await EnqueueDueAsync());
        Assert.Equal(1, await QueuedAsync(id));
    }

    [Fact]
    public async Task Refuses_bad_addresses_the_same_address_twice_and_unreadable_calendars()
    {
        using var local = await PostAsync(_olga, new { url = "https://app.example.test/ical/v1/abc.ics" });
        await ProblemResponse.AssertProblemAsync(local, HttpStatusCode.BadRequest, "validation_failed");
        await SubscribeAsync(_olga);
        using var twice = await PostAsync(_olga, new { url = Url.Replace("https", "webcal", StringComparison.Ordinal) });
        await ProblemResponse.AssertProblemAsync(twice, HttpStatusCode.Conflict, "conflict");

        _fetcher.Fail(IcsSyncErrors.Timeout);
        using var failed = await _olga.PostAsJsonAsync($"/api/v1/calendars/{_club}/ics-subscriptions/preview", new { url = Url }, Ct);
        await ProblemResponse.AssertProblemAsync(failed, HttpStatusCode.UnprocessableEntity, "ics_fetch_failed");
        Assert.Equal("timeout", (string)(await failed.JsonAsync())["reason"]!);
        _fetcher.ServeText("<html>");
        using var html = await _olga.PostAsJsonAsync($"/api/v1/calendars/{_club}/ics-subscriptions/preview", new { url = Url }, Ct);
        await ProblemResponse.AssertProblemAsync(html, HttpStatusCode.UnprocessableEntity, "ics_invalid");
    }

    [Fact]
    public async Task The_plan_limits_number_and_interval()
    {
        await _host.DisposeAsync();
        _host = await StartAsync(s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "0"; // everyone is on Free: 1 subscription, daily
        });
        var (_, nina) = await PersonAsync("nina");
        _club = await nina.CreateCalendarAsync("Own");

        using var often = await PostAsync(nina, new { url = Url, intervalMinutes = 60 });
        await ProblemResponse.AssertProblemAsync(often, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Equal(1440, (int)(await SubscribeAsync(nina))["intervalMinutes"]!);
        using var second = await PostAsync(nina, new { url = Url + "?2" });
        await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, "plan_limit_reached");
        Assert.Equal("ics_subscriptions", (string)(await second.JsonAsync())["limit"]!["key"]!);
    }

    private Task<ApiTestHost> StartAsync(Action<Dictionary<string, string?>>? configure = null) => ApiTestHost.StartAsync(postgres, configure, s =>
    {
        s.AddSingleton<ICalendarFetcher>(_fetcher);
        s.AddSingleton<IClock>(_clock);
    });

    private static string[] Event(string uid, string title, string date = "20271201", params string[] more) =>
        ["BEGIN:VEVENT", "UID:" + uid, "SUMMARY:" + title, "DTSTART;VALUE=DATE:" + date, .. more, "END:VEVENT"];

    /// <summary>Runs the sync as the worker's job would.</summary>
    private async Task SyncAsync(Guid id)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IcsSyncService>().RunAsync(id, Ct);
    }

    private async Task<int> EnqueueDueAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IcsSyncService>().EnqueueDueAsync(Ct);
    }

    private Task<int> QueuedAsync(Guid id) =>
        _host.QueryAsync(db => db.Set<Job>().CountAsync(j => j.DedupeKey == IcsSyncJob.DedupeKey(id), Ct));

    private Task<IcsSubscription> StoredAsync(Guid id) =>
        _host.QueryAsync(db => db.Set<IcsSubscription>().AsNoTracking().SingleAsync(s => s.Id == id, Ct));

    private Task<List<Event>> EventsAsync() =>
        _host.QueryAsync(db => db.Set<Event>().AsNoTracking().Include(e => e.Exceptions).Where(e => e.CalendarId == _club && e.DeletedAt == null).ToListAsync(Ct));

    /// <summary>Title and author, oldest first.</summary>
    private async Task<IEnumerable<(string, string?)>> RevisionsAsync(Guid ev)
    {
        using var response = await _olga.GetAsync(new Uri($"/api/v1/events/{ev}/revisions", UriKind.Relative), Ct);
        return (await response.JsonAsync())["items"]!.AsArray().Reverse().Select(r => ((string)r!["title"]!, (string?)r["changedBy"]?["displayName"])).ToList();
    }

    private Task<HttpResponseMessage> PostAsync(HttpClient client, object body) =>
        client.PostAsJsonAsync($"/api/v1/calendars/{_club}/ics-subscriptions", body, Ct);

    private async Task<JsonNode> SubscribeAsync(HttpClient client)
    {
        using var response = await PostAsync(client, new { url = Url });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task<JsonNode> ListedAsync()
    {
        using var response = await _olga.GetAsync(new Uri($"/api/v1/calendars/{_club}/ics-subscriptions", UriKind.Relative), Ct);
        return Assert.Single((await response.JsonAsync())["items"]!.AsArray())!;
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", "*");
        return request;
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }

    /// <summary>An external server whose answer the test sets.</summary>
    private sealed class FakeFetcher : ICalendarFetcher
    {
        private CalendarFetchResult _next = CalendarFetchResult.Failed(IcsSyncErrors.Unreachable);

        public string? LastETag { get; private set; }

        public void Serve(params string[][] events) =>
            ServeText(string.Join("\r\n", ["BEGIN:VCALENDAR", "VERSION:2.0", .. events.SelectMany(e => e), "END:VCALENDAR", string.Empty]));

        public void ServeText(string content) => _next = CalendarFetchResult.Fetched(content, "\"etag\"");

        public void Fail(string error) => _next = CalendarFetchResult.Failed(error);

        public Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, string? lastModified, CancellationToken cancellationToken = default)
        {
            LastETag = etag;
            return Task.FromResult(_next);
        }
    }
}
