using System.Net;
using System.Text.Json.Nodes;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using static SCalendarPlus.IntegrationTests.CalDav.CalDavClient;

namespace SCalendarPlus.IntegrationTests.CalDav;

/// <summary>
/// The CalDAV server (ical-caldav.md §3) as a calendar app sees it. Setup: group "Lions" (Olga owner, Mia member =
/// contribute) owning the calendar "Club"; both connect with an app password.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class CalDavServerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Meeting = """
        SUMMARY:Meeting
        DTSTART;TZID=Europe/Berlin:20261102T180000
        DTEND;TZID=Europe/Berlin:20261102T200000
        """;

    private readonly List<IDisposable> _disposables = [];
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _mia = null!;
    private CalDavClient _olgaDav = null!;
    private CalDavClient _miaDav = null!;
    private Guid _miaPassword;
    private string _miaEmail = null!;
    private Guid _club;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => StartAsync(null);

    private async ValueTask StartAsync(Action<Dictionary<string, string?>>? configure)
    {
        _host = await ApiTestHost.StartAsync(postgres, configure);
        (_, _, _olga, _olgaDav, _) = await PersonAsync("olga");
        var lions = await _olga.CreateGroupAsync();
        (var miaId, _miaEmail, _mia, _miaDav, _miaPassword) = await PersonAsync("mia");
        await _host.AddMemberAsync(lions, miaId, GroupRole.Member);
        _club = await _olga.CreateCalendarAsync("Club", lions);
    }

    public async ValueTask DisposeAsync()
    {
        _disposables.ForEach(d => d.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Clients_find_the_calendars_from_the_server_address()
    {
        using (var wellKnown = await _miaDav.SendAsync("PROPFIND", "/.well-known/caldav"))
        {
            Assert.Equal(HttpStatusCode.MovedPermanently, wellKnown.StatusCode);
            Assert.Equal("/dav/", wellKnown.Headers.Location!.ToString());
        }

        var principal = (await _miaDav.PropFindAsync("/dav/", "<d:current-user-principal/>")).Descendants(D + "current-user-principal").Single().Value;
        var home = (await _miaDav.PropFindAsync(principal, "<c:calendar-home-set/>")).Descendants(C + "calendar-home-set").Single().Value;
        Assert.Equal(_miaDav.Home, home);

        var calendars = await _miaDav.PropFindAsync(home, "<d:displayname/><d:resourcetype/><d:nonsense/>", "1");
        var club = calendars.Elements(D + "response").Single(r => r.Element(D + "href")!.Value == _miaDav.Calendar(_club));
        Assert.Equal("Club", club.Descendants(D + "displayname").Single().Value);
        Assert.Single(club.Descendants(C + "calendar"));
        Assert.Contains("404", club.Elements(D + "propstat").Single(p => p.Descendants(D + "nonsense").Any()).Element(D + "status")!.Value, StringComparison.Ordinal);

        using var options = await _miaDav.SendAsync("OPTIONS", home);
        Assert.Contains("calendar-access", string.Join(',', options.Headers.GetValues("DAV")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_an_active_app_password_of_the_same_account_signs_in()
    {
        using (var anonymous = _host.CreateClient(csrfHeader: false))
        using (var response = await anonymous.SendAsync(new HttpRequestMessage(new HttpMethod("PROPFIND"), "/dav/"), Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.StartsWith("Basic", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        }

        // Neither the session cookie nor the account password works.
        using (var response = await _mia.SendAsync(new HttpRequestMessage(new HttpMethod("PROPFIND"), "/dav/"), Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using (var client = new CalDavClient(Http(_host, _miaEmail, ApiTestHost.Password), _miaDav.UserId))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await client.StatusAsync("PROPFIND", "/dav/"));
        }

        // The app password is no api credential, and other users' paths do not exist.
        Assert.Equal(HttpStatusCode.Unauthorized, await _miaDav.StatusAsync("GET", "/api/v1/calendars"));
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("PROPFIND", _olgaDav.Calendar(_club)));

        using (var revoked = await _mia.DeleteAsync(new Uri($"/api/v1/app-passwords/{_miaPassword}", UriKind.Relative), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await _miaDav.StatusAsync("PROPFIND", "/dav/"));
    }

    [Fact]
    public async Task A_password_reset_revokes_app_passwords()
    {
        using (var forgot = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/auth/forgot-password", new { email = _miaEmail }))
        {
            Assert.True(forgot.IsSuccessStatusCode);
        }

        var (_, userId, token) = ApiTestHost.LinkIn(await _host.SingleEmailToAsync(_miaEmail));
        using (var reset = await _mia.SendJsonAsync(HttpMethod.Post, "/api/v1/auth/reset-password", new { userId, token, newPassword = "another battery staple" }))
        {
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await _miaDav.StatusAsync("PROPFIND", "/dav/"));
        Assert.Equal(HttpStatusCode.MultiStatus, await _olgaDav.StatusAsync("PROPFIND", "/dav/"));
    }

    [Fact]
    public async Task Events_are_created_changed_and_deleted_with_etags()
    {
        var path = _miaDav.Calendar(_club) + "abc%20d.ics";
        Assert.Equal(HttpStatusCode.Created, await _miaDav.PutAsync(path, Ics("m@app", Meeting), ("If-None-Match", "*")));
        Assert.Equal(HttpStatusCode.PreconditionFailed, await _miaDav.PutAsync(path, Ics("m@app", Meeting), ("If-None-Match", "*")));

        var (text, etag) = await _miaDav.GetAsync(path);
        Assert.Contains("UID:m@app", text, StringComparison.Ordinal);
        Assert.Contains("DTSTART;TZID=Europe/Berlin:20261102T180000", text, StringComparison.Ordinal);
        var ev = await SingleEventAsync(_olga);
        Assert.Equal("Meeting", (string)ev["title"]!);

        // Sending back what was read changes nothing.
        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.PutAsync(path, text, ("If-Match", etag)));
        Assert.Equal(etag, (await _miaDav.GetAsync(path)).ETag);
        Assert.Equal(HttpStatusCode.NotModified, await _miaDav.StatusAsync("GET", path, null, ("If-None-Match", etag)));

        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.PutAsync(path, Ics("m@app", Meeting.Replace("SUMMARY:Meeting", "SUMMARY:Moved", StringComparison.Ordinal)), ("If-Match", etag)));
        Assert.Equal("Moved", (string)(await SingleEventAsync(_olga))["title"]!);
        Assert.Equal(HttpStatusCode.PreconditionFailed, await _miaDav.PutAsync(path, Ics("m@app", Meeting), ("If-Match", etag)));
        Assert.Equal(HttpStatusCode.PreconditionFailed, await _miaDav.StatusAsync("DELETE", path, null, ("If-Match", etag)));

        // The same UID under another name is a duplicate.
        Assert.Equal(HttpStatusCode.Forbidden, await _miaDav.PutAsync(_miaDav.Calendar(_club) + "other.ics", Ics("m@app", Meeting)));

        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.StatusAsync("DELETE", path));
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("GET", path));
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("DELETE", path));
        Assert.Equal(HttpStatusCode.Created, await _miaDav.PutAsync(path, Ics("m@app", Meeting)));
    }

    [Fact]
    public async Task Cover_titles_survive_changes_from_a_calendar_app()
    {
        // No calendar app knows cover titles, so none can send them back.
        var (created, _) = await _olga.CreateEventAsync(new
        {
            calendarId = _club,
            title = "Therapy",
            coverTitle = "Appointment",
            start = new { dateTime = "2026-11-02T18:00:00", timeZone = "Europe/Berlin" },
            end = new { dateTime = "2026-11-02T19:00:00" },
            recurrence = new { rrule = "FREQ=WEEKLY;COUNT=5" },
        });
        var id = (Guid)created["id"]!;
        using (var patched = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}/occurrences/2026-11-09T17:00:00Z", new { coverTitle = "Away" }, ifMatch: "*"))
        {
            Assert.True(patched.IsSuccessStatusCode, await patched.Content.ReadAsStringAsync(Ct));
        }

        var path = $"{_olgaDav.Calendar(_club)}{id}.ics";
        var (text, etag) = await _olgaDav.GetAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, await _olgaDav.PutAsync(path, text.Replace("SUMMARY:Therapy", "SUMMARY:Session", StringComparison.Ordinal), ("If-Match", etag)));

        var (body, _) = await _olga.GetEventAsync(id);
        Assert.Equal("Session", (string?)body["title"]);
        Assert.Equal("Appointment", (string?)body["coverTitle"]);
        Assert.Equal("Away", (string?)Assert.Single(body["exceptions"]!.AsArray())!["coverTitle"]);
    }

    [Fact]
    public async Task A_series_with_changed_and_cancelled_occurrences_round_trips()
    {
        var path = _miaDav.Calendar(_club) + "series.ics";
        var master = Meeting + "\nRRULE:FREQ=WEEKLY;COUNT=5\nEXDATE;TZID=Europe/Berlin:20261109T180000";
        const string Changed = """
            RECURRENCE-ID;TZID=Europe/Berlin:20261116T180000
            SUMMARY:Later
            DTSTART;TZID=Europe/Berlin:20261116T190000
            DTEND;TZID=Europe/Berlin:20261116T210000
            """;
        Assert.Equal(HttpStatusCode.Created, await _miaDav.PutAsync(path, Ics("s@app", master, Changed)));
        var (text, etag) = await _miaDav.GetAsync(path);
        Assert.Contains("RRULE:FREQ=WEEKLY;COUNT=5", text, StringComparison.Ordinal);
        Assert.Contains("EXDATE;TZID=Europe/Berlin:20261109T180000", text, StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Later", text, StringComparison.Ordinal);

        // The exception is dropped, another occurrence cancelled.
        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.PutAsync(path, Ics("s@app", master + "\nEXDATE;TZID=Europe/Berlin:20261123T180000"), ("If-Match", etag)));
        (text, _) = await _miaDav.GetAsync(path);
        Assert.DoesNotContain("SUMMARY:Later", text, StringComparison.Ordinal);
        Assert.Contains("20261123T180000", text, StringComparison.Ordinal);
        Assert.Contains("20261109T180000", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Per_event_permissions_apply()
    {
        var open = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "Open"));
        var busy = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "Surprise"));
        var hidden = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "Secret"));
        await _olga.SetOverridesAsync(busy, EventApi.User(_miaDav.UserId, "free_busy"));
        await _olga.SetOverridesAsync(hidden, EventApi.User(_miaDav.UserId, "none"));
        var collection = _miaDav.Calendar(_club);

        var listing = await _miaDav.PropFindAsync(collection, "<d:getetag/><c:calendar-data/>", "1");
        Assert.Equal(3, Hrefs(listing).Count); // the calendar and two events
        Assert.DoesNotContain("Secret", listing.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Surprise", listing.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(hidden.ToString(), listing.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("GET", $"{collection}{hidden}.ics"));

        // Contribute: own events only.
        foreach (var id in new[] { open, busy })
        {
            var (text, _) = await _miaDav.GetAsync($"{collection}{id}.ics");
            Assert.Equal(HttpStatusCode.Forbidden, await _miaDav.PutAsync($"{collection}{id}.ics", text.Replace("SUMMARY:", "SUMMARY:x", StringComparison.Ordinal)));
            Assert.Equal(HttpStatusCode.Forbidden, await _miaDav.StatusAsync("DELETE", $"{collection}{id}.ics"));
        }

        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("DELETE", $"{collection}{hidden}.ics"));
        Assert.Equal("Open", (string)(await _olga.GetEventAsync(open)).Body["title"]!);

        // An editor's change keeps the event's own permissions.
        var secret = $"{_olgaDav.Calendar(_club)}{hidden}.ics";
        var (mine, etag) = await _olgaDav.GetAsync(secret);
        Assert.Equal(HttpStatusCode.NoContent, await _olgaDav.PutAsync(secret, mine.Replace("SUMMARY:Secret", "SUMMARY:Still secret", StringComparison.Ordinal), ("If-Match", etag)));
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("GET", $"{collection}{hidden}.ics"));
    }

    [Fact]
    public async Task Sync_collection_reports_what_the_user_may_know()
    {
        var collection = _miaDav.Calendar(_club);
        var first = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "First"));
        var hidden = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "Hidden"));
        await _olga.SetOverridesAsync(hidden, EventApi.User(_miaDav.UserId, "none"));

        var (initial, token) = await _miaDav.SyncAsync(collection);
        Assert.Equal([$"{collection}{first}.ics"], initial.Keys);

        var second = await _olga.CreateEventIdAsync(EventApi.Timed(_club, "Second"));
        await _olga.SetOverridesAsync(first, EventApi.User(_miaDav.UserId, "none"));
        var (changes, next) = await _miaDav.SyncAsync(collection, token);
        Assert.True(changes[$"{collection}{second}.ics"]);
        Assert.False(changes[$"{collection}{first}.ics"]);
        Assert.NotEqual(token, next);

        var body = $"<d:sync-collection {Namespaces}><d:sync-token>nonsense</d:sync-token><d:prop><d:getetag/></d:prop></d:sync-collection>";
        using var response = await _miaDav.SendAsync("REPORT", collection, body);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("valid-sync-token", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queries_filter_by_time_and_uid_and_multiget_reports_missing_events()
    {
        var collection = _miaDav.Calendar(_club);
        await _miaDav.PutAsync(collection + "a.ics", Ics("a@app", Meeting));
        await _miaDav.PutAsync(collection + "b.ics", Ics("b@app", Meeting.Replace("202611", "202612", StringComparison.Ordinal)));

        async Task<IReadOnlyList<string>> QueryAsync(string filter) => Hrefs(await _miaDav.MultiStatusAsync(
            "REPORT", collection, $"""<c:calendar-query {Namespaces}><d:prop><d:getetag/></d:prop><c:filter><c:comp-filter name="VCALENDAR">{filter}</c:comp-filter></c:filter></c:calendar-query>"""));

        Assert.Equal(2, (await QueryAsync("""<c:comp-filter name="VEVENT"/>""")).Count);
        Assert.Equal([collection + "b.ics"], await QueryAsync("""<c:comp-filter name="VEVENT"><c:time-range start="20261201T000000Z"/></c:comp-filter>"""));
        Assert.Equal([collection + "a.ics"], await QueryAsync("""<c:comp-filter name="VEVENT"><c:prop-filter name="UID"><c:text-match>a@app</c:text-match></c:prop-filter></c:comp-filter>"""));
        Assert.Empty(await QueryAsync("""<c:comp-filter name="VTODO"/>"""));

        var multiget = await _miaDav.MultiStatusAsync(
            "REPORT", collection, $"<c:calendar-multiget {Namespaces}><d:prop><c:calendar-data/></d:prop><d:href>{collection}a.ics</d:href><d:href>{collection}gone.ics</d:href></c:calendar-multiget>");
        Assert.Contains("UID:a@app", multiget.Elements(D + "response").First().Value, StringComparison.Ordinal);
        Assert.Contains("404", multiget.Elements(D + "response").Last().Element(D + "status")!.Value, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.BadRequest, await _miaDav.StatusAsync("REPORT", collection, "<!DOCTYPE x [<!ENTITY e \"x\">]><x>&e;</x>"));
    }

    [Fact]
    public async Task Alarms_belong_to_the_user_who_set_them()
    {
        var id = await _mia.CreateEventIdAsync(EventApi.Timed(_club));
        var path = $"{_miaDav.Calendar(_club)}{id}.ics";
        var (text, etag) = await _miaDav.GetAsync(path);
        var before = await _olgaDav.GetAsync($"{_olgaDav.Calendar(_club)}{id}.ics");
        var alarm = "BEGIN:VALARM\r\nACTION:DISPLAY\r\nDESCRIPTION:Go\r\nTRIGGER:-PT15M\r\nEND:VALARM\r\n";
        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.PutAsync(path, text.Replace("END:VEVENT", alarm + "END:VEVENT", StringComparison.Ordinal), ("If-Match", etag)));

        Assert.Contains("TRIGGER:-PT15M", (await _miaDav.GetAsync(path)).Text, StringComparison.Ordinal);
        Assert.Equal(before, await _olgaDav.GetAsync($"{_olgaDav.Calendar(_club)}{id}.ics"));
        Assert.Empty(await RevisionTitlesAsync(id));
    }

    [Fact]
    public async Task Changes_from_calendar_apps_add_a_revision()
    {
        var id = await _mia.CreateEventIdAsync(EventApi.Timed(_club, "Training"));
        var path = $"{_miaDav.Calendar(_club)}{id}.ics";
        var (text, etag) = await _miaDav.GetAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, await _miaDav.PutAsync(path, text.Replace("SUMMARY:Training", "SUMMARY:Match", StringComparison.Ordinal), ("If-Match", etag)));

        Assert.Equal(["Match", "Training"], await RevisionTitlesAsync(id));
    }

    private async Task<string[]> RevisionTitlesAsync(Guid id)
    {
        using var response = await _mia.GetAsync(new Uri($"/api/v1/events/{id}/revisions", UriKind.Relative), Ct);
        return [.. (await response.JsonAsync())["items"]!.AsArray().Select(r => (string)r!["title"]!)];
    }

    [Fact]
    public async Task Events_move_between_calendars()
    {
        var other = await _mia.CreateCalendarAsync("Private");
        var third = await _mia.CreateCalendarAsync("Work");
        var from = _miaDav.Calendar(other) + "x.ics";
        var to = _miaDav.Calendar(third) + "y.ics";
        Assert.Equal(HttpStatusCode.Created, await _miaDav.PutAsync(from, Ics("x@app", Meeting)));
        Assert.Equal(HttpStatusCode.Created, await _miaDav.StatusAsync("MOVE", from, null, ("Destination", "https://localhost" + to)));
        Assert.Equal(HttpStatusCode.NotFound, await _miaDav.StatusAsync("GET", from));
        Assert.Contains("SUMMARY:Meeting", (await _miaDav.GetAsync(to)).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VTODO\r\nUID:t\r\nSUMMARY:Task\r\nEND:VTODO\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nnonsense")]
    public async Task Unusable_objects_are_refused(string ics) =>
        Assert.Equal(HttpStatusCode.Forbidden, await _miaDav.PutAsync(_miaDav.Calendar(_club) + "t.ics", ics));

    [Fact]
    public async Task Calendars_of_the_free_plan_are_read_only()
    {
        await _host.DisposeAsync();
        await StartAsync(settings => (settings["Billing:Provider"], settings["Plans:TrialDays"]) = ("stripe", "0"));
        var id = await _olga.CreateEventIdAsync(EventApi.Timed(_club));
        var collection = _olgaDav.Calendar(_club);
        Assert.Contains("SUMMARY:Board meeting", (await _olgaDav.GetAsync($"{collection}{id}.ics")).Text, StringComparison.Ordinal);
        Assert.Empty((await _olgaDav.PropFindAsync(collection, "<d:current-user-privilege-set/>")).Descendants(D + "write-content"));
        Assert.Equal(HttpStatusCode.Forbidden, await _olgaDav.PutAsync(collection + "n.ics", Ics("n@app", Meeting)));
        Assert.Equal(HttpStatusCode.Forbidden, await _olgaDav.StatusAsync("DELETE", $"{collection}{id}.ics"));
    }

    private async Task<JsonNode> SingleEventAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/events?from=2026-11-01T00:00:00Z&to=2026-12-01T00:00:00Z&calendarIds={_club}", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return Assert.Single((await response.JsonAsync())["items"]!.AsArray())!;
    }

    private async Task<(Guid Id, string Email, HttpClient Web, CalDavClient Dav, Guid PasswordId)> PersonAsync(string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        var web = await _host.SignedInClientAsync(email);
        var (dav, passwordId) = await ConnectAsync(_host, web, id, email);
        _disposables.AddRange([web, dav]);
        return (id, email, web, dav, passwordId);
    }
}
