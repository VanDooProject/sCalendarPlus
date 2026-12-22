using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Webhooks;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Webhooks;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Webhooks;

/// <summary>
/// Webhooks (api.md §7) with a fake endpoint. Setup: Olga owns the group "Lions" and its calendar "Club"; Mia is a
/// member and has a webhook on it.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class WebhookTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string[] _allTypes = [.. WebhookEventTypes.Subscribable];

    private static readonly string[] _withPing = ["event.created", "ping"];

    private readonly List<HttpClient> _clients = [];
    private readonly FakeSender _endpoint = new();
    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private Guid _miaId;
    private Guid _lions;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync();
        (_, _olga) = await PersonAsync("olga");
        _lions = await _olga.CreateGroupAsync();
        (_miaId, _mia) = await PersonAsync("mia");
        await _host.AddMemberAsync(_lions, _miaId, GroupRole.Member);
        _club = await _olga.CreateCalendarAsync("Club", _lions);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Sends_signed_messages_about_created_changed_and_deleted_events()
    {
        var (id, secret) = await CreateAsync(_mia);
        var ev = await _olga.CreateEventIdAsync(Body("Training"));
        await RunJobsAsync();
        await PatchAsync(ev, new { title = "Match" });
        await RunJobsAsync();
        using var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{ev}", ifMatch: "*");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await RunJobsAsync();

        Assert.Equal(["event.created", "event.updated", "event.deleted"], _endpoint.Types);
        var first = _endpoint.Requests[0];
        var body = JsonNode.Parse(first.Body)!;
        Assert.Equal((first.DeliveryId, "event.created", ev, "Training", "read"), ((Guid)body["id"]!, (string)body["type"]!, (Guid)body["data"]!["id"]!, (string)body["data"]!["title"]!, (string)body["data"]!["myLevel"]!));
        Assert.Equal(first.Signature, WebhookSignature.Create(secret, _clock.GetCurrentInstant(), first.Body));
        Assert.Equal("Match", (string)Data(1)["title"]!);
        Assert.Equal(["id", "calendarId"], Data(2).AsObject().Select(p => p.Key));

        var log = await DeliveriesAsync(_mia, id);
        Assert.Equal(["event.deleted", "event.updated", "event.created"], log.Select(d => (string)d!["type"]!));
        Assert.All(log, d => Assert.Equal(("succeeded", 1, 200), ((string)d!["status"]!, (int)d["attempts"]!, (int)d["responseCode"]!)));
    }

    [Fact]
    public async Task Sends_only_what_its_owner_may_see()
    {
        var (id, _) = await CreateAsync(_mia);
        var ev = await _olga.CreateEventIdAsync(Body("Secret"));
        await _olga.SetOverridesAsync(ev, EventApi.Everyone("none"));
        await RunJobsAsync();
        Assert.Empty(_endpoint.Requests); // hidden before anything was sent: not even its id
        await PatchAsync(ev, new { title = "Still secret", coverTitle = "Occupied" });
        await RunJobsAsync();
        Assert.Empty(_endpoint.Requests);
        Assert.Empty(await DeliveriesAsync(_mia, id));

        await _olga.SetOverridesAsync(ev, EventApi.Everyone("free_busy"));
        await RunJobsAsync();
        Assert.Equal(("event.updated", null), (_endpoint.Types.Single(), (string?)Data(0)["title"]));
        Assert.Equal("Occupied", (string?)Data(0)["coverTitle"]);
        Assert.DoesNotContain("secret", _endpoint.Requests[0].Body, StringComparison.OrdinalIgnoreCase);

        await _olga.SetOverridesAsync(ev, EventApi.Everyone("none"));
        await RunJobsAsync();
        Assert.Equal("event.deleted", _endpoint.Types[^1]); // known before, gone for them now
        await PatchAsync(ev, new { title = "Secret again" });
        await RunJobsAsync();
        Assert.Equal(2, _endpoint.Requests.Count);
    }

    [Fact]
    public async Task Waiting_messages_are_dropped_when_the_owner_loses_access()
    {
        var (id, _) = await CreateAsync(_mia);
        _endpoint.Fail(500);
        await _olga.CreateEventIdAsync(Body("Training"));
        await RunJobsAsync();
        Assert.Single(_endpoint.Requests);

        await _host.QueryAsync(db => db.GroupMembers.Where(m => m.UserId == _miaId).ExecuteDeleteAsync(Ct));
        _endpoint.Fail(null);
        _clock.Advance(Duration.FromMinutes(2));
        await TickAsync();
        await RunJobsAsync();

        Assert.Single(_endpoint.Requests);
        Assert.Empty(await DeliveriesAsync(_mia, id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sends_nothing_for_a_suspended_or_deleted_owner(bool suspended)
    {
        await CreateAsync(_mia);
        _endpoint.Fail(500);
        await _olga.CreateEventIdAsync(Body("Training"));
        await RunJobsAsync();
        Assert.Single(_endpoint.Requests);

        var now = _clock.GetCurrentInstant();
        await _host.QueryAsync(db => suspended
            ? db.Users.Where(u => u.Id == _miaId).ExecuteUpdateAsync(u => u.SetProperty(x => x.SuspendedAt, now), Ct)
            : db.Users.Where(u => u.Id == _miaId).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletedAt, now), Ct));
        _endpoint.Fail(null);
        await _olga.CreateEventIdAsync(Body("Match"));
        _clock.Advance(Duration.FromMinutes(2));
        await TickAsync();
        await RunJobsAsync();

        Assert.Single(_endpoint.Requests); // neither the waiting message nor the new one
    }

    [Fact]
    public async Task Failures_are_retried_later_and_do_not_hold_up_other_messages()
    {
        var (id, _) = await CreateAsync(_mia);
        _endpoint.Fail(500);
        await _olga.CreateEventIdAsync(Body("A"));
        await RunJobsAsync();
        await _olga.CreateEventIdAsync(Body("B"));
        await RunJobsAsync();
        Assert.Single(_endpoint.Requests); // pauses for a minute

        _endpoint.Fail(null);
        Assert.Equal(0, await TickAsync());
        _clock.Advance(Duration.FromMinutes(1));
        Assert.Equal(1, await TickAsync());
        await RunJobsAsync();

        Assert.Equal(["A", "B", "A"], _endpoint.Requests.Select((_, i) => (string)Data(i)["title"]!));
        Assert.Equal(_endpoint.Requests[0].DeliveryId, _endpoint.Requests[2].DeliveryId);
        Assert.Equal([1, 2], (await DeliveriesAsync(_mia, id)).Select(d => (int)d!["attempts"]!));
        Assert.Equal(0, (int)(await ListedAsync(_mia))["failureCount"]!);
    }

    [Fact]
    public async Task Gives_up_a_message_after_a_day_and_trims_the_log_after_a_month()
    {
        var (id, _) = await CreateAsync(_mia);
        _endpoint.Fail(500);
        await _olga.CreateEventIdAsync(Body("A"));
        await RunJobsAsync();

        _clock.Advance(Duration.FromHours(25));
        await TickAsync();
        await RunJobsAsync();
        Assert.Single(_endpoint.Requests);
        var entry = Assert.Single(await DeliveriesAsync(_mia, id))!;
        Assert.Equal(("failed", "http_error", 500), ((string)entry["status"]!, (string)entry["error"]!, (int)entry["responseCode"]!));

        _clock.Advance(Duration.FromDays(30)); // Mia's session has expired too
        await TickAsync();
        Assert.False(await _host.QueryAsync(db => db.WebhookDeliveries.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Is_switched_off_after_many_failures_and_starts_afresh_when_switched_on()
    {
        var (id, _) = await CreateAsync(_mia);
        await _host.QueryAsync(db => db.Webhooks.ExecuteUpdateAsync(s => s.SetProperty(w => w.FailureCount, Webhook.FailuresToDisable - 1), Ct));
        _endpoint.Fail(null, WebhookErrors.Timeout);
        await _olga.CreateEventIdAsync(Body("A"));
        await RunJobsAsync();

        var listed = await ListedAsync(_mia);
        Assert.Equal((false, true), ((bool)listed["enabled"]!, (bool)listed["disabledByFailures"]!));
        Assert.Equal("failed", (string)Assert.Single(await DeliveriesAsync(_mia, id))!["status"]!);
        await _olga.CreateEventIdAsync(Body("B"));
        Assert.Equal(0, await QueuedAsync()); // nobody listens
        using var test = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/webhooks/{id}/test");
        await ProblemResponse.AssertProblemAsync(test, HttpStatusCode.Conflict, "conflict");

        using var on = await _mia.SendJsonAsync(HttpMethod.Patch, $"/api/v1/webhooks/{id}", new { enabled = true });
        Assert.Equal((true, 0), ((bool)(await on.JsonAsync())["enabled"]!, (int)(await on.JsonAsync())["failureCount"]!));
        _endpoint.Fail(null);
        using var ping = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/webhooks/{id}/test");
        Assert.Equal(HttpStatusCode.Accepted, ping.StatusCode);
        await RunJobsAsync();
        Assert.Equal("ping", _endpoint.Types[^1]);
    }

    [Fact]
    public async Task Reports_calendar_changes_and_moves_between_calendars()
    {
        var other = await _olga.CreateCalendarAsync("Other", _lions);
        await CreateAsync(_mia, [_club, other]);
        var (clubOnly, _) = await CreateAsync(_mia, [_club]);
        using var rename = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/calendars/{_club}", new { name = "Lions Club" }, "*");
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        await RunJobsAsync();
        Assert.Equal(["calendar.updated", "calendar.updated"], _endpoint.Types);
        Assert.Equal("Lions Club", (string)Data(0)["name"]!);

        var ev = await _olga.CreateEventIdAsync(Body("Training"));
        await RunJobsAsync();
        _endpoint.Requests.Clear();
        using var move = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{ev}/move", new { targetCalendarId = other }, "*");
        Assert.True(move.IsSuccessStatusCode, await move.Content.ReadAsStringAsync(Ct));
        await RunJobsAsync();
        Assert.Equal(["event.deleted", "event.updated"], _endpoint.Types.Order());
        Assert.Equal("event.deleted", (string)(await DeliveriesAsync(_mia, clubOnly))[0]!["type"]!);
    }

    [Fact]
    public async Task Sends_only_the_chosen_types()
    {
        await CreateAsync(_mia, events: ["event.deleted"]);
        await _olga.CreateEventIdAsync(Body("A"));
        await RunJobsAsync();
        Assert.Empty(_endpoint.Requests);
    }

    [Fact]
    public async Task Refuses_bad_input_and_hides_webhooks_of_others()
    {
        foreach (var url in new[] { "http://example.org/hook", "https://example.org:8443/hook", "https://me:pw@example.org/", "ftp://example.org/", "hook" })
        {
            await RefusedAsync(new { url, calendarIds = new[] { _club }, events = _allTypes });
        }

        await RefusedAsync(new { url = FakeSender.Url, calendarIds = Array.Empty<Guid>(), events = _allTypes });
        await RefusedAsync(new { url = FakeSender.Url, calendarIds = new[] { _club }, events = _withPing });
        var foreign = await _olga.CreateCalendarAsync("Private");
        await RefusedAsync(new { url = FakeSender.Url, calendarIds = new[] { _club, foreign }, events = _allTypes });

        var (id, secret) = await CreateAsync(_mia);
        Assert.DoesNotContain(secret, (await ListedAsync(_mia)).ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, await _host.QueryAsync(db => db.Webhooks.Select(w => w.ProtectedSecret).SingleAsync(Ct)), StringComparison.Ordinal);
        using var others = await _olga.SendJsonAsync(HttpMethod.Get, $"/api/v1/webhooks/{id}/deliveries");
        await ProblemResponse.AssertProblemAsync(others, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task The_plan_limits_the_number_and_the_oldest_keep_working()
    {
        await _host.DisposeAsync();
        _host = await StartAsync(s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "0"; // everyone is on Free
            s["Plans:Free:Webhooks"] = "1";
        });
        var (ninaId, nina) = await PersonAsync("nina");
        _club = await nina.CreateCalendarAsync("Own");
        await CreateAsync(nina);
        using var second = await nina.SendJsonAsync(HttpMethod.Post, "/api/v1/webhooks", new { url = FakeSender.Url, calendarIds = new[] { _club }, events = _allTypes });
        await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.PaymentRequired, "plan_limit_reached");
        Assert.Equal("webhooks", (string)(await second.JsonAsync())["limit"]!["key"]!);

        // Left from a bigger plan.
        await _host.QueryAsync(async db =>
        {
            db.Webhooks.Add(new Webhook { Id = Guid.CreateVersion7(), OwnerId = ninaId, Name = "Newer", Url = FakeSender.Url, CalendarIds = [_club], Events = [.. _allTypes], ProtectedSecret = "x" });
            return await db.SaveChangesAsync(Ct);
        });
        await nina.CreateEventIdAsync(Body("A"));
        await RunJobsAsync();
        Assert.Single(_endpoint.Requests);
        using var list = await nina.SendJsonAsync(HttpMethod.Get, "/api/v1/webhooks");
        Assert.Equal([false, true], (await list.JsonAsync())["items"]!.AsArray().Select(w => (bool)w!["overLimit"]!));
    }

    private Task<ApiTestHost> StartAsync(Action<Dictionary<string, string?>>? configure = null) => ApiTestHost.StartAsync(postgres, configure, s =>
    {
        s.AddSingleton<IWebhookSender>(_endpoint);
        s.AddSingleton<IClock>(_clock);
    });

    private object Body(string title) => EventApi.AllDay(_club, title);

    private JsonNode Data(int index) => JsonNode.Parse(_endpoint.Requests[index].Body)!["data"]!;

    private async Task RefusedAsync(object body)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/webhooks", body);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    private async Task PatchAsync(Guid eventId, object body)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", body, "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<(Guid Id, string Secret)> CreateAsync(HttpClient client, Guid[]? calendarIds = null, string[]? events = null)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, "/api/v1/webhooks", new { url = FakeSender.Url, calendarIds = calendarIds ?? [_club], events = events ?? _allTypes });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return ((Guid)body["webhook"]!["id"]!, (string)body["secret"]!);
    }

    private static async Task<JsonNode> ListedAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Get, "/api/v1/webhooks");
        return Assert.Single((await response.JsonAsync())["items"]!.AsArray())!;
    }

    private static async Task<JsonArray> DeliveriesAsync(HttpClient client, Guid id)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Get, $"/api/v1/webhooks/{id}/deliveries");
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private async Task<int> TickAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WebhookDispatcher>().EnqueueDueAsync(Ct);
    }

    private Task<int> QueuedAsync() => _host.QueryAsync(db => db.Set<Job>().CountAsync(j => j.Type.StartsWith("webhook."), Ct));

    /// <summary>Runs the queued webhook jobs as the worker would, until none is left.</summary>
    private async Task RunJobsAsync()
    {
        while (await _host.QueryAsync(db => db.Set<Job>().AsNoTracking().Where(j => j.Type.StartsWith("webhook.")).OrderBy(j => j.RunAt).FirstOrDefaultAsync(Ct)) is { } job)
        {
            await using var scope = _host.Api.Services.CreateAsyncScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<WebhookDispatcher>();
            await (job.Type == WebhookFanOutJob.Type
                ? dispatcher.FanOutAsync(JsonSerializer.Deserialize<WebhookFanOutJob>(job.Payload, JobContext.PayloadJson)!, Ct)
                : dispatcher.DeliverAsync(JsonSerializer.Deserialize<WebhookDeliverJob>(job.Payload, JobContext.PayloadJson)!.WebhookId, Ct));
            await _host.QueryAsync(db => db.Set<Job>().Where(j => j.Id == job.Id).ExecuteDeleteAsync(Ct));
        }
    }

    private async Task<(Guid Id, HttpClient Client)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client);
    }

    private sealed class FakeSender : IWebhookSender
    {
        public const string Url = "https://hooks.example.org/in";

        private WebhookSendResult _next = new(200, null);

        public List<WebhookRequest> Requests { get; } = [];

        public IReadOnlyList<string> Types => [.. Requests.Select(r => r.Type)];

        /// <summary>Answers with <paramref name="code"/>, or fails with <paramref name="error"/>; neither: succeeds again.</summary>
        public void Fail(int? code, string? error = null) =>
            _next = code is null && error is null ? new(200, null) : new(code, error ?? WebhookErrors.HttpError);

        public Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(_next);
        }
    }
}
