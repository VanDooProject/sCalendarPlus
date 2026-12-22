using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;

namespace SCalendarPlus.IntegrationTests.Events;

/// <summary>Who hears about invitations and changes. Mia owns the calendar and invites Vic and Max, who read it.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class AttendeeNotificationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _mia = null!;
    private HttpClient _vic = null!;
    private HttpClient _max = null!;
    private Guid _miaId;
    private Guid _vicId;
    private Guid _maxId;
    private string _vicEmail = null!;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_miaId, _mia, _) = await PersonAsync("mia");
        (_vicId, _vic, _vicEmail) = await PersonAsync("vic");
        (_maxId, _max, _) = await PersonAsync("max");
        _calendar = await _mia.CreateCalendarAsync("Club");
        await _host.GrantAsync(_calendar, _vicId, CalendarLevel.Read);
        await _host.GrantAsync(_calendar, _maxId, CalendarLevel.Read);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Invited_people_hear_of_the_invitation_and_of_relevant_changes()
    {
        var ev = await CreateAsync();
        await InviteAsync(ev, _miaId, _vicId);
        Assert.Equal(["Invitation: Training"], await TitlesAsync(_vic));
        Assert.Empty(await TitlesAsync(_mia)); // invited herself
        Assert.Contains("mia invites you.", Assert.Single(await _host.EmailsToAsync(_vicEmail)).TextBody, StringComparison.Ordinal);

        await PatchAsync($"/api/v1/events/{ev}", new { description = "Bring shoes" });
        Assert.Single(await TitlesAsync(_vic));

        await PatchAsync($"/api/v1/events/{ev}", new { location = "Pitch 3" });
        await PatchAsync($"/api/v1/events/{ev}", new { status = "cancelled" });
        Assert.Equal(["Cancelled: Training", "Changed: Training", "Invitation: Training"], await TitlesAsync(_vic));
        Assert.Empty(await TitlesAsync(_mia));

        await DeleteAsync($"/api/v1/events/{ev}"); // cancelled before: nothing new; the entries about it disappear
        Assert.Empty(await TitlesAsync(_vic));
    }

    [Fact]
    public async Task A_deleted_event_is_announced_but_not_to_those_who_declined_or_lost_access()
    {
        var ev = await CreateAsync();
        await InviteAsync(ev, _vicId, _maxId);
        await DeclineAsync(_max, ev);
        await DeleteAsync($"/api/v1/events/{ev}");
        Assert.Equal(["Cancelled: Training"], await TitlesAsync(_vic));
        Assert.Empty(await TitlesAsync(_max));

        var secret = await CreateAsync("Secret");
        await InviteAsync(secret, _maxId);
        await _mia.SetOverridesAsync(secret, EventApi.User(_maxId, "free_busy"));
        await DeleteAsync($"/api/v1/events/{secret}");
        Assert.Empty(await TitlesAsync(_max));
    }

    [Fact]
    public async Task Past_events_are_changed_silently()
    {
        var ev = await _mia.CreateEventIdAsync(EventApi.AllDay(_calendar, "Training", "2020-01-01", "2020-01-02"));
        await InviteAsync(ev, _vicId);
        await DeleteAsync($"/api/v1/events/{ev}");
        Assert.Empty(await TitlesAsync(_vic));
    }

    [Fact]
    public async Task Single_dates_and_following_dates_of_a_series_are_announced()
    {
        var (body, _) = await _mia.CreateEventAsync(new { calendarId = _calendar, title = "Training", start = new { date = "2040-01-02" }, end = new { date = "2040-01-03" }, recurrence = new { rrule = "FREQ=DAILY;COUNT=5" } });
        var series = (Guid)body["id"]!;
        await InviteAsync(series, _vicId);

        await PatchAsync($"/api/v1/events/{series}/occurrences/2040-01-03", new { location = "Hall" });
        await DeleteAsync($"/api/v1/events/{series}/occurrences/2040-01-04");
        using (var split = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{series}/split", new { recurrenceId = "2040-01-05", title = "Later", location = "Gym" }, "*"))
        {
            Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(["Changed: Later", "Cancelled: Training", "Changed: Training", "Invitation: Training"], await TitlesAsync(_vic));
    }

    [Fact]
    public async Task Restoring_a_version_is_announced()
    {
        var ev = await CreateAsync();
        await InviteAsync(ev, _vicId);
        await PatchAsync($"/api/v1/events/{ev}", new { location = "Pitch 3" });
        await RestoreAsync(ev, 1);
        Assert.Equal(["Changed: Training", "Changed: Training", "Invitation: Training"], await TitlesAsync(_vic));

        await DeleteAsync($"/api/v1/events/{ev}");
        await RestoreAsync(ev, 3);
        Assert.Equal(["Changed: Training", "Cancelled: Training"], (await TitlesAsync(_vic)).Take(2));
    }

    [Fact]
    public async Task Changes_from_calendar_apps_are_announced()
    {
        var ev = await CreateAsync();
        await InviteAsync(ev, _vicId);

        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            const string Ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//t//EN\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTAMP:20390101T000000Z\r\nDTSTART;VALUE=DATE:20400109\r\nSUMMARY:Training\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
            var ics = scope.ServiceProvider.GetRequiredService<EventIcsService>();
            Assert.True(await ics.ReplaceAsync(_miaId, ev, ics.Read(Ics, DateTimeZone.Utc, _calendar, _miaId), cancellationToken: Ct));
        }

        Assert.Equal(["Changed: Training", "Invitation: Training"], await TitlesAsync(_vic));
    }

    private Task<Guid> CreateAsync(string title = "Training") => _mia.CreateEventIdAsync(EventApi.AllDay(_calendar, title, "2040-01-02", "2040-01-03"));

    private async Task InviteAsync(Guid eventId, params Guid[] userIds)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{eventId}/attendees", new { userIds });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task DeclineAsync(HttpClient client, Guid eventId)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{eventId}/rsvp", new { response = "declined" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task PatchAsync(string path, object body)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Patch, path, body, "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task RestoreAsync(Guid eventId, int revision)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{eventId}/revisions/{revision}/restore", ifMatch: "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task DeleteAsync(string path)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Delete, path, null, "*");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string?[]> TitlesAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/v1/notifications", UriKind.Relative), Ct);
        return [.. (await response.JsonAsync())["items"]!.AsArray().Select(i => (string?)i!["title"])];
    }

    private async Task<(Guid Id, HttpClient Client, string Email)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client, email);
    }
}
