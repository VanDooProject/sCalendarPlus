using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using static SCalenderPlus.IntegrationTests.CalDav.CalDavClient;

namespace SCalenderPlus.IntegrationTests.CalDav;

/// <summary>Connecting accounts and linking their calendars through the api, against our own CalDAV server in a second host.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class CalDavConnectionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Connections = "/api/v1/caldav-connections";

    private ApiTestHost _remote = null!;
    private RemoteServer _server = null!;
    private ApiTestHost _host = null!;
    private HttpClient _remoteWeb = null!;
    private HttpClient _web = null!;
    private CalDavClient _dav = null!;
    private string _remoteEmail = null!;
    private string _password = null!;
    private Guid _remoteCalendar;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _remote = await ApiTestHost.StartAsync(postgres);
        _server = new RemoteServer(_remote);
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.Replace(ServiceDescriptor.Singleton<IDavTransport>(_server)));
        _remoteEmail = ApiTestHost.UniqueEmail();
        var remoteUser = await _remote.CreateUserAsync(_remoteEmail);
        _remoteWeb = await _remote.SignedInClientAsync(_remoteEmail);
        (_dav, _) = await ConnectAsync(_remote, _remoteWeb, remoteUser, _remoteEmail);
        using var issued = await _remoteWeb.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Sync" });
        _password = (string)(await issued.JsonAsync())["password"]!;
        _remoteCalendar = await _remoteWeb.CreateCalendarAsync("Zoho");
        var email = ApiTestHost.UniqueEmail();
        await _host.CreateUserAsync(email);
        _web = await _host.SignedInClientAsync(email);
        _calendar = await _web.CreateCalendarAsync("Mine");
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
    public async Task An_account_is_connected_its_calendar_linked_and_synced()
    {
        var connection = await SendAsync(HttpMethod.Post, Connections, HttpStatusCode.Created, Account());
        Assert.Equal("dav.example.com", (string)connection!["name"]!);
        Assert.DoesNotContain(_password, connection.ToJsonString(), StringComparison.Ordinal);
        await SendAsync(HttpMethod.Post, Connections, HttpStatusCode.Conflict, Account());

        var path = $"{Connections}/{connection["id"]}";
        var remote = Assert.Single((await SendAsync(HttpMethod.Get, $"{path}/calendars", HttpStatusCode.OK))!["items"]!.AsArray())!;
        Assert.Equal(("Zoho", false), ((string)remote["name"]!, (bool)remote["readOnly"]!));

        await _web.CreateEventIdAsync(EventApi.Timed(_calendar, "Dentist"));
        await SendAsync(HttpMethod.Post, $"{path}/links", HttpStatusCode.BadRequest, new { url = "https://other.example.com/x/", mode = "two_way", calendarId = _calendar });
        await SendAsync(HttpMethod.Post, $"{path}/links", HttpStatusCode.BadRequest, new { url = (string)remote["url"]!, mode = "live_only", calendarId = _calendar });
        var link = await SendAsync(HttpMethod.Post, $"{path}/links", HttpStatusCode.Created, new { url = (string)remote["url"]!, mode = "two_way", calendarId = _calendar });
        await SendAsync(HttpMethod.Post, $"{path}/links", HttpStatusCode.Conflict, new { url = (string)remote["url"]!, mode = "live_only" });
        await RunAsync((Guid)link!["id"]!);

        var listed = (await SendAsync(HttpMethod.Get, Connections, HttpStatusCode.OK))!["items"]![0]!["links"]![0]!;
        Assert.Equal((1, null, "two_way"), ((int)listed["eventCount"]!, (string?)listed["lastError"], (string)listed["mode"]!));
        Assert.Single(Hrefs(await _dav.PropFindAsync(_dav.Calendar(_remoteCalendar), "<d:getetag/>", "1")), h => h.EndsWith(".ics", StringComparison.Ordinal));

        // Disconnecting forgets the account and leaves the events alone.
        await SendAsync(HttpMethod.Delete, path, HttpStatusCode.NoContent);
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.CalDavLinks.AnyAsync(Ct));
        Assert.True(await db.Events.AnyAsync(e => e.CalendarId == _calendar && e.DeletedAt == null, Ct));
        var audit = await _host.AuditEventsAsync(CalDavAuditActions.ResourceType, (Guid)connection["id"]!);
        Assert.Equal([CalDavAuditActions.Connected, CalDavAuditActions.Linked, CalDavAuditActions.Disconnected], audit.Select(a => a.Action));
        Assert.DoesNotContain(audit, a => $"{a.Before}{a.After}".Contains(_remoteEmail, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failures_name_the_reason_and_store_nothing()
    {
        await FailsAsync(Account(password: "wrong"), "access_denied");
        _server.Down = true;
        await FailsAsync(Account(), "unreachable");
        _server.Down = false;
        foreach (var url in new[] { "http://dav.example.com/", "https://user:pw@dav.example.com/", "https://dav.example.com:22/", "ftp://dav.example.com", "https://" })
        {
            await SendAsync(HttpMethod.Post, Connections, HttpStatusCode.BadRequest, Account(url));
        }

        Assert.Empty((await SendAsync(HttpMethod.Get, Connections, HttpStatusCode.OK))!["items"]!.AsArray());
    }

    [Fact]
    public async Task A_new_password_is_tried_first_and_resumes_the_sync()
    {
        var path = $"{Connections}/{(await SendAsync(HttpMethod.Post, Connections, HttpStatusCode.Created, Account()))!["id"]}";
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().CalDavConnections.ExecuteUpdateAsync(s => s.SetProperty(c => c.NeedsReconnect, true), Ct);
        }

        await SendAsync(HttpMethod.Patch, path, HttpStatusCode.UnprocessableEntity, new { password = "wrong" });
        Assert.True((bool)(await SendAsync(HttpMethod.Get, Connections, HttpStatusCode.OK))!["items"]![0]!["needsReconnect"]!);
        var updated = await SendAsync(HttpMethod.Patch, path, HttpStatusCode.OK, new { password = _password, name = "Work" });
        Assert.Equal((false, "Work"), ((bool)updated!["needsReconnect"]!, (string)updated["name"]!));
    }

    private object Account(string serverUrl = "dav.example.com", string? password = null) => new { serverUrl, username = _remoteEmail, password = password ?? _password };

    private async Task FailsAsync(object account, string reason) =>
        Assert.Equal(reason, (string)(await SendAsync(HttpMethod.Post, Connections, HttpStatusCode.UnprocessableEntity, account))!["reason"]!);

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, HttpStatusCode expected, object? body = null)
    {
        using var response = await _web.SendJsonAsync(method, path, body, contentType: method == HttpMethod.Patch ? "application/merge-patch+json" : "application/json");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private async Task RunAsync(Guid linkId)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CalDavSyncService>().RunAsync(linkId, cancellationToken: Ct);
    }
}
