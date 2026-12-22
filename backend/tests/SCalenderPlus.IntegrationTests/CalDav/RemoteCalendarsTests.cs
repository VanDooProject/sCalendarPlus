using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using Npgsql;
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

/// <summary>Live access to a remote calendar (<see cref="IRemoteCalendars"/>), against our own CalDAV server in a second host.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class RemoteCalendarsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly Instant _start = Instant.FromUtc(2026, 11, 1, 0, 0);
    private static readonly Instant _end = Instant.FromUtc(2026, 12, 1, 0, 0);

    private ApiTestHost _remote = null!;
    private RemoteServer _server = null!;
    private ApiTestHost _host = null!;
    private HttpClient _web = null!;
    private CalDavClient _dav = null!;
    private string _email = null!;
    private string _password = null!;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _remote = await ApiTestHost.StartAsync(postgres);
        _server = new RemoteServer(_remote);
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.Replace(ServiceDescriptor.Singleton<IDavTransport>(_server)));
        _email = ApiTestHost.UniqueEmail();
        var userId = await _remote.CreateUserAsync(_email);
        _web = await _remote.SignedInClientAsync(_email);
        (_dav, _) = await ConnectAsync(_remote, _web, userId, _email);
        using var issued = await _web.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Client" });
        _password = (string)(await issued.JsonAsync())["password"]!;
        _calendar = await _web.CreateCalendarAsync("Zoho");
    }

    public async ValueTask DisposeAsync()
    {
        _dav.Dispose();
        _web.Dispose();
        _server.Dispose();
        await _host.DisposeAsync();
        await _remote.DisposeAsync();
    }

    [Fact]
    public async Task Discovery_finds_the_calendars_from_any_address()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<Application.CalDav.CalDavClient>();
        foreach (var address in new[] { "https://localhost/", "https://localhost/dav/", $"https://localhost{_dav.Home}", $"https://localhost{_dav.Calendar(_calendar)}" })
        {
            var found = await client.DiscoverAsync(new DavCredentials(_email, _password), new Uri(address), Ct);
            var calendar = Assert.Single(found);
            Assert.Equal(("Zoho", false, $"https://localhost{_dav.Calendar(_calendar)}"), (calendar.Name, calendar.ReadOnly, calendar.Url.AbsoluteUri));
        }

        await Assert.ThrowsAsync<RemoteCalendarAccessDeniedException>(() => client.DiscoverAsync(new DavCredentials(_email, "wrong"), RemoteServer.Url, Ct));
    }

    [Fact]
    public async Task Busy_times_are_expanded_without_free_and_cancelled_events()
    {
        var path = _dav.Calendar(_calendar);
        const string Series = """
            SUMMARY:Weekly
            DTSTART;TZID=Europe/Berlin:20261102T180000
            DTEND;TZID=Europe/Berlin:20261102T190000
            RRULE:FREQ=WEEKLY;COUNT=3
            EXDATE;TZID=Europe/Berlin:20261109T180000
            """;
        const string Moved = """
            RECURRENCE-ID;TZID=Europe/Berlin:20261116T180000
            SUMMARY:Weekly
            DTSTART;TZID=Europe/Berlin:20261117T080000
            DTEND;TZID=Europe/Berlin:20261117T090000
            """;
        Assert.Equal(HttpStatusCode.Created, await _dav.PutAsync(path + "s.ics", Ics("s@x", Series, Moved)));
        Assert.Equal(HttpStatusCode.Created, await _dav.PutAsync(path + "f.ics", Ics("f@x", "SUMMARY:Free\nDTSTART:20261103T100000Z\nDTEND:20261103T110000Z\nTRANSP:TRANSPARENT")));
        Assert.Equal(HttpStatusCode.Created, await _dav.PutAsync(path + "c.ics", Ics("c@x", "SUMMARY:Off\nDTSTART:20261104T100000Z\nDTEND:20261104T110000Z\nSTATUS:CANCELLED")));
        Assert.Equal(HttpStatusCode.Created, await _dav.PutAsync(path + "d.ics", Ics("d@x", "SUMMARY:Trip\nDTSTART;VALUE=DATE:20261120\nDTEND;VALUE=DATE:20261122")));

        var busy = await RunAsync(r => r.BusyAsync(LinkId, _start, _end, Ct));

        Assert.True(busy.IsComplete);
        Assert.Equal(
            [
                new RemoteBusyTime("d@x", null, null, new LocalDate(2026, 11, 20), new LocalDate(2026, 11, 22)),
                new RemoteBusyTime("s@x", Instant.FromUtc(2026, 11, 2, 17, 0), Instant.FromUtc(2026, 11, 2, 18, 0)),
                new RemoteBusyTime("s@x", Instant.FromUtc(2026, 11, 17, 7, 0), Instant.FromUtc(2026, 11, 17, 8, 0)),
            ],
            busy.Items.OrderBy(b => b.Uid, StringComparer.Ordinal).ThenBy(b => b.Start));
    }

    [Fact]
    public async Task Events_are_created_once_read_and_deleted()
    {
        var booking = new RemoteEvent("b-1@booking", "Visit; Mia, 2 people", "Line 1\nLine 2", "Room 1", Instant.FromUtc(2026, 11, 5, 9, 0), Instant.FromUtc(2026, 11, 5, 9, 30));
        var first = await RunAsync(r => r.CreateAsync(LinkId, booking, Ct));
        var again = await RunAsync(r => r.CreateAsync(LinkId, booking, Ct));
        Assert.Equal(first.Href, again.Href);
        Assert.Single((await RunAsync(r => r.BusyAsync(LinkId, _start, _end, Ct))).Items);

        var read = await RunAsync(r => r.GetAsync(LinkId, first.Href, Ct));
        Assert.Equal(booking, read! with { ETag = null });

        await RunAsync(async r =>
        {
            await r.DeleteAsync(LinkId, first.Href, Ct);
            await r.DeleteAsync(LinkId, first.Href, Ct);
            return true;
        });
        Assert.Null(await RunAsync(r => r.GetAsync(LinkId, first.Href, Ct)));
    }

    [Fact]
    public async Task Failures_are_told_apart()
    {
        _server.Down = true;
        await Assert.ThrowsAsync<RemoteCalendarUnreachableException>(() => RunAsync(r => r.BusyAsync(LinkId, _start, _end, Ct)));
        _server.Down = false;
        _password = "wrong";
        await Assert.ThrowsAsync<RemoteCalendarAccessDeniedException>(() => RunAsync(r => r.BusyAsync(LinkId, _start, _end, Ct)));
    }

    [Fact]
    public async Task A_live_only_link_cannot_have_a_local_calendar()
    {
        var error = await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => SeedAsync(calendarId: Guid.NewGuid()));
        Assert.Equal("ck_caldav_links_live_only", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
    }

    private Guid LinkId { get; set; }

    private async Task<T> RunAsync<T>(Func<IRemoteCalendars, Task<T>> action)
    {
        await SeedAsync();
        await using var scope = _host.Api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IRemoteCalendars>());
    }

    /// <summary>A live-only link of a new local user to the remote calendar.</summary>
    private async Task SeedAsync(Guid? calendarId = null)
    {
        var userId = await _host.CreateUserAsync(ApiTestHost.UniqueEmail());
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new CalDavConnection
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = "Zoho",
            ServerUrl = RemoteServer.Url.AbsoluteUri,
            Username = _email,
            ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect(_password),
        };
        var link = new CalDavLink { Id = Guid.CreateVersion7(), Url = $"https://localhost{_dav.Calendar(_calendar)}", Name = "Zoho", Mode = CalDavLinkMode.LiveOnly, CalendarId = calendarId };
        connection.Links.Add(link);
        db.CalDavConnections.Add(connection);
        await db.SaveChangesAsync(Ct);
        LinkId = link.Id;
    }
}
