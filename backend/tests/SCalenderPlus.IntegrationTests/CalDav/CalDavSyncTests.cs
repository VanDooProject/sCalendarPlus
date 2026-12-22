using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using static SCalenderPlus.IntegrationTests.CalDav.CalDavClient;

namespace SCalenderPlus.IntegrationTests.CalDav;

/// <summary>The two-way sync with a remote calendar (ical-caldav.md §4), against our own CalDAV server in a second host.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class CalDavSyncTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Meeting = "SUMMARY:Meeting\nDTSTART:20261103T100000Z\nDTEND:20261103T110000Z";

    private ApiTestHost _remote = null!;
    private RemoteServer _server = null!;
    private ApiTestHost _host = null!;
    private HttpClient _remoteWeb = null!;
    private HttpClient _web = null!;
    private CalDavClient _dav = null!;
    private Guid _userId;
    private Guid _calendar;
    private Guid _link;
    private string _path = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _remote = await ApiTestHost.StartAsync(postgres);
        _server = new RemoteServer(_remote);
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.Replace(ServiceDescriptor.Singleton<IDavTransport>(_server)));

        var remoteEmail = ApiTestHost.UniqueEmail();
        var remoteUser = await _remote.CreateUserAsync(remoteEmail);
        _remoteWeb = await _remote.SignedInClientAsync(remoteEmail);
        (_dav, _) = await ConnectAsync(_remote, _remoteWeb, remoteUser, remoteEmail);
        using var issued = await _remoteWeb.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Sync" });
        var password = (string)(await issued.JsonAsync())["password"]!;
        _path = _dav.Calendar(await _remoteWeb.CreateCalendarAsync("Zoho"));

        var email = ApiTestHost.UniqueEmail();
        _userId = await _host.CreateUserAsync(email);
        _web = await _host.SignedInClientAsync(email);
        _calendar = await _web.CreateCalendarAsync("Mine");
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new CalDavConnection
        {
            Id = Guid.CreateVersion7(),
            UserId = _userId,
            Name = "Zoho",
            ServerUrl = RemoteServer.Url.AbsoluteUri,
            Username = remoteEmail,
            ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect(password),
        };
        var link = new CalDavLink { Id = _link = Guid.CreateVersion7(), Url = $"https://localhost{_path}", Name = "Zoho", Mode = CalDavLinkMode.TwoWay, CalendarId = _calendar };
        connection.Links.Add(link);
        db.CalDavConnections.Add(connection);
        await db.SaveChangesAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _dav.Dispose();
        _web.Dispose();
        _remoteWeb.Dispose();
        _server.Dispose();
        await _host.DisposeAsync();
        await _remote.DisposeAsync();
    }

    [Fact]
    public async Task Changes_travel_both_ways_without_an_echo()
    {
        await PutRemoteAsync("a", Meeting);
        var own = await CreateLocalAsync("Dentist");
        await SyncAsync();
        Assert.Equal(["Dentist", "Meeting"], await LocalTitlesAsync());
        Assert.Equal(["Dentist", "Meeting"], await RemoteTitlesAsync());

        await PutRemoteAsync("a", Meeting.Replace("Meeting", "Moved", StringComparison.Ordinal));
        await PatchLocalAsync(own, new { title = "Dentist 2" });
        await SyncAsync();
        Assert.Equal(["Dentist 2", "Moved"], await LocalTitlesAsync());
        Assert.Equal(["Dentist 2", "Moved"], await RemoteTitlesAsync());

        await AssertQuietAsync();
    }

    [Fact]
    public async Task Series_with_changed_occurrences_survive_the_round_trip()
    {
        const string Series = "SUMMARY:Weekly\nDTSTART;TZID=Europe/Berlin:20261102T180000\nDTEND;TZID=Europe/Berlin:20261102T190000\nRRULE:FREQ=WEEKLY;COUNT=5\nEXDATE;TZID=Europe/Berlin:20261109T180000";
        const string Moved = "RECURRENCE-ID;TZID=Europe/Berlin:20261116T180000\nSUMMARY:Weekly late\nDTSTART;TZID=Europe/Berlin:20261116T200000\nDTEND;TZID=Europe/Berlin:20261116T210000";
        await PutRemoteAsync("s", Series, Moved);
        await SyncAsync();
        await AssertQuietAsync();

        await PatchLocalAsync(await LocalIdAsync("Weekly"), new { location = "Hall" });
        await SyncAsync();
        var (text, _) = await _dav.GetAsync(_path + "s.ics");
        Assert.Contains("LOCATION:Hall", text, StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Weekly late", text, StringComparison.Ordinal);
        Assert.Contains("EXDATE", text, StringComparison.Ordinal);
        await AssertQuietAsync();
    }

    [Fact]
    public async Task Changes_on_both_sides_are_merged_and_the_local_value_wins_on_the_same_field()
    {
        await PutRemoteAsync("a", Meeting);
        await SyncAsync();
        var id = await LocalIdAsync("Meeting");

        await PutRemoteAsync("a", Meeting.Replace("Meeting", "Theirs", StringComparison.Ordinal) + "\nLOCATION:Room 5");
        await PatchLocalAsync(id, new { title = "Ours" });
        await SyncAsync();

        var (text, _) = await _dav.GetAsync(_path + "a.ics");
        Assert.Contains("SUMMARY:Ours", text, StringComparison.Ordinal);
        Assert.Contains("LOCATION:Room 5", text, StringComparison.Ordinal);
        var local = await LocalAsync(id);
        Assert.Equal(("Ours", "Room 5"), ((string)local["title"]!, (string)local["location"]!));
        await AssertQuietAsync();
    }

    [Fact]
    public async Task A_change_during_the_upload_is_not_overwritten()
    {
        await PutRemoteAsync("a", Meeting);
        await SyncAsync();
        await PatchLocalAsync(await LocalIdAsync("Meeting"), new { title = "Ours" });
        _server.Before = async request =>
        {
            if (request.Method == "PUT")
            {
                _server.Before = null;
                await PutRemoteAsync("a", Meeting + "\nLOCATION:Late");
            }
        };
        await SyncAsync();
        Assert.Equal(["Meeting"], await RemoteTitlesAsync());

        await SyncAsync();
        var (text, _) = await _dav.GetAsync(_path + "a.ics");
        Assert.Contains("SUMMARY:Ours", text, StringComparison.Ordinal);
        Assert.Contains("LOCATION:Late", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deletions_travel_both_ways_and_an_edit_wins_over_a_deletion()
    {
        foreach (var name in new[] { "a", "b", "c", "d" })
        {
            await PutRemoteAsync(name, Meeting.Replace("Meeting", name, StringComparison.Ordinal));
        }

        await SyncAsync();
        await DeleteLocalAsync(await LocalIdAsync("a"));
        Assert.Equal(HttpStatusCode.NoContent, await _dav.StatusAsync("DELETE", _path + "b.ics"));
        await DeleteLocalAsync(await LocalIdAsync("c"));
        await PutRemoteAsync("c", Meeting.Replace("Meeting", "c edited", StringComparison.Ordinal));
        await PatchLocalAsync(await LocalIdAsync("d"), new { title = "d edited" });
        Assert.Equal(HttpStatusCode.NoContent, await _dav.StatusAsync("DELETE", _path + "d.ics"));

        await SyncAsync();
        Assert.Equal(["c edited", "d edited"], await LocalTitlesAsync());
        Assert.Equal(["c edited", "d edited"], await RemoteTitlesAsync());
        await AssertQuietAsync();
    }

    [Fact]
    public async Task Many_remote_deletions_wait_for_a_confirmation()
    {
        for (var i = 0; i < 12; i++)
        {
            await PutRemoteAsync($"e{i}", Meeting);
        }

        await SyncAsync();
        for (var i = 0; i < 12; i++)
        {
            await _dav.StatusAsync("DELETE", $"{_path}e{i}.ics");
        }

        var link = await SyncAsync(expected: CalDavErrors.ManyDeletions);
        Assert.Equal(12, link.PendingDeletions);
        Assert.Equal(12, (await LocalTitlesAsync()).Count);

        link = await SyncAsync(confirm: true);
        Assert.Equal(0, link.PendingDeletions);
        Assert.Empty(await LocalTitlesAsync());
    }

    [Fact]
    public async Task Failures_change_nothing_and_a_refused_sign_in_stops_the_account()
    {
        await PutRemoteAsync("a", Meeting);
        await SyncAsync();
        _server.Down = true;
        var link = await SyncAsync(expected: CalDavErrors.Unreachable);
        Assert.Equal(1, link.ConsecutiveFailures);
        _server.Down = false;

        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var connection = await db.CalDavConnections.SingleAsync(c => c.UserId == _userId, Ct);
            connection.ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect("wrong");
            await db.SaveChangesAsync(Ct);
        }

        await SyncAsync(expected: CalDavErrors.AccessDenied);
        link = await SyncAsync(expected: CalDavErrors.AccessDenied);
        Assert.True(link.Connection!.NeedsReconnect);
        Assert.Equal(["Meeting"], await LocalTitlesAsync());
    }

    [Fact]
    public async Task Events_with_their_own_permissions_are_not_sent()
    {
        var shared = await CreateLocalAsync("Shared");
        await _web.SetOverridesAsync(await CreateLocalAsync("Private"), EventApi.Everyone("none"));
        await SyncAsync();
        Assert.Equal(["Shared"], await RemoteTitlesAsync());

        await _web.SetOverridesAsync(shared, EventApi.Everyone("none"));
        await SyncAsync();
        Assert.Empty(await RemoteTitlesAsync());
        Assert.Equal(["Private", "Shared"], await LocalTitlesAsync());
    }

    [Fact]
    public async Task Local_changes_make_a_calendar_due()
    {
        await SyncAsync();
        Assert.False(await QueuedAsync());
        await CreateLocalAsync("New");
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var past = SystemClock.Instance.GetCurrentInstant() - Duration.FromMinutes(5);
            await db.CalDavLinks.Where(l => l.Id == _link).ExecuteUpdateAsync(s => s.SetProperty(l => l.LastRunAt, past), Ct);
        }

        Assert.True(await QueuedAsync());
    }

    private async Task<bool> QueuedAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalDavSyncService>().EnqueueDueAsync(Ct);
        var key = CalDavSyncJob.DedupeKey(_link);
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<SCalenderPlus.Infrastructure.Jobs.Job>().AnyAsync(j => j.DedupeKey == key, Ct);
    }

    private async Task<CalDavLink> SyncAsync(string? expected = null, bool confirm = false)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalDavSyncService>().RunAsync(_link, confirm, Ct);
        var link = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CalDavLinks.AsNoTracking().Include(l => l.Connection).SingleAsync(l => l.Id == _link, Ct);
        Assert.Equal(expected, link.LastError);
        return link;
    }

    /// <summary>Two more runs, the second with a full listing, write nothing on either side.</summary>
    private async Task AssertQuietAsync()
    {
        var before = await StateAsync();
        _server.Methods.Clear();
        await SyncAsync();
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().CalDavLinks.Where(l => l.Id == _link)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.CTag, (string?)null).SetProperty(l => l.SentSeq, (long?)null), Ct);
        }

        await SyncAsync();
        Assert.DoesNotContain(_server.Methods, m => m is "PUT" or "DELETE");
        Assert.Equal(before, await StateAsync());
    }

    private async Task<long> StateAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().CalendarChanges.Where(c => c.CalendarId == _calendar).MaxAsync(c => c.Seq, Ct);
    }

    private async Task PutRemoteAsync(string name, params string[] events) =>
        Assert.True(await _dav.PutAsync($"{_path}{name}.ics", Ics($"{name}@remote", events)) is HttpStatusCode.Created or HttpStatusCode.NoContent);

    private Task<Guid> CreateLocalAsync(string title) => _web.CreateEventIdAsync(EventApi.Timed(_calendar, title));

    private async Task PatchLocalAsync(Guid id, object patch)
    {
        using var response = await _web.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}", patch, "*", "application/merge-patch+json");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task DeleteLocalAsync(Guid id)
    {
        using var response = await _web.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{id}", ifMatch: "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<JsonNode> LocalAsync(Guid id) => (await _web.GetEventAsync(id)).Body;

    private Task<IReadOnlyList<string>> LocalTitlesAsync() => TitlesAsync(_host, _calendar);

    private Task<IReadOnlyList<string>> RemoteTitlesAsync() => TitlesAsync(_remote, Guid.Parse(_path.TrimEnd('/').Split('/')[^1]));

    private static async Task<IReadOnlyList<string>> TitlesAsync(ApiTestHost host, Guid calendarId)
    {
        await using var scope = host.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Events
            .Where(e => e.CalendarId == calendarId && e.DeletedAt == null).OrderBy(e => e.Title).Select(e => e.Title).ToListAsync(Ct);
    }

    private async Task<Guid> LocalIdAsync(string title)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Events
            .Where(e => e.CalendarId == _calendar && e.Title == title && e.DeletedAt == null).Select(e => e.Id).SingleAsync(Ct);
    }
}
