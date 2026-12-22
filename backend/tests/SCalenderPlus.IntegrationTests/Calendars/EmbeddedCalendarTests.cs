using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Calendars;

/// <summary>The calendar widget's public endpoints: only links made for a website, only what their level allows.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EmbeddedCalendarTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string November = "/api/v1/embed/calendar/events?from=2026-11-01T00:00:00Z&to=2026-12-01T00:00:00Z";
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_widget_shows_only_what_the_link_level_allows()
    {
        await StartAsync();
        var club = await _olga.CreateCalendarAsync("Club");
        await _olga.CreateEventIdAsync(new
        {
            calendarId = club,
            title = "Training",
            description = "Bring shoes",
            location = "Gym",
            start = new { dateTime = "2026-11-03T18:00:00", timeZone = "Europe/Berlin" },
            end = new { dateTime = "2026-11-03T20:00:00" },
            recurrence = new { rrule = "FREQ=WEEKLY;COUNT=2" },
        });
        var hidden = await _olga.CreateEventIdAsync(EventApi.Timed(club, title: "Board meeting"));
        await _olga.SetOverridesAsync(hidden, new { principal = new { type = "anonymous" }, level = "none" });
        var restricted = await _olga.CreateEventIdAsync(EventApi.Timed(club, title: "Interview", start: "2026-11-05T09:00:00", end: "2026-11-05T10:00:00"));
        await _olga.SetOverridesAsync(restricted, new { principal = new { type = "anonymous" }, level = "free_busy" });
        await _olga.CreateEventIdAsync(EventApi.Timed(club, title: "Optional", start: "2026-11-06T09:00:00", end: "2026-11-06T10:00:00", transparency: "transparent"));
        var other = await _olga.CreateCalendarAsync("Private");
        await _olga.CreateEventIdAsync(EventApi.Timed(other, title: "Dentist"));

        var read = await CreateLinkAsync(club, "read");
        var info = await GetAsync("/api/v1/embed/calendar", read);
        Assert.Equal("Club", (string)info["name"]!);
        Assert.Equal("read", (string)info["level"]!);
        Assert.False((bool)info["poweredBy"]!); // self-host

        var seen = await GetAsync(November, read);
        Assert.Equal(["Training", null, "Optional", "Training"], seen["items"]!.AsArray().Select(e => (string?)e!["title"]));
        Assert.Equal("Bring shoes", (string)seen["items"]![0]!["description"]!);
        Assert.Equal("Gym", (string)seen["items"]![0]!["location"]!);
        foreach (var secret in new[] { "Board meeting", "Interview", "Dentist", "Olga", hidden.ToString(), "createdBy", "hasOverrides", "myLevel" })
        {
            Assert.DoesNotContain(secret, seen.ToJsonString(), StringComparison.Ordinal);
        }

        var busy = await GetAsync(November, await CreateLinkAsync(club, "free_busy"));
        Assert.Equal(3, busy["items"]!.AsArray().Count); // the transparent event is free time
        Assert.All(busy["items"]!.AsArray(), e => Assert.Null(e!["title"]));
        foreach (var secret in new[] { "Training", "Bring shoes", "Gym", "Optional" })
        {
            Assert.DoesNotContain(secret, busy.ToJsonString(), StringComparison.Ordinal);
        }

        Assert.NotNull((await _host.QueryAsync(db => db.ShareLinks.AsNoTracking().FirstAsync(l => l.Embed && l.CalendarId == club, Ct))).LastUsedAt);
    }

    [Fact]
    public async Task Other_revoked_and_unknown_links_do_not_open()
    {
        await StartAsync();
        var club = await _olga.CreateCalendarAsync("Club");
        var token = await CreateLinkAsync(club, "read");
        await GetAsync(November, token);

        await RefusedAsync(await CreateLinkAsync(club, "read", embed: false));
        await RefusedAsync(null);
        await RefusedAsync("short");
        await RefusedAsync(new string('x', 43));

        var id = (await _host.QueryAsync(db => db.ShareLinks.AsNoTracking().SingleAsync(l => l.Embed, Ct))).Id;
        using var revoke = await _olga.DeleteAsync(new Uri($"/api/v1/share-links/{id}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        await RefusedAsync(token);
    }

    [Fact]
    public async Task Windows_are_limited_to_two_months()
    {
        await StartAsync();
        var token = await CreateLinkAsync(await _olga.CreateCalendarAsync("Club"), "read");
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/embed/calendar/events?from=2026-01-01T00:00:00Z&to=2026-04-01T00:00:00Z", token);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Free_embeds_one_calendar_and_names_the_product()
    {
        await StartAsync(s => s["Billing:Provider"] = "stripe");
        var first = await _olga.CreateCalendarAsync("Club");
        var second = await _olga.CreateCalendarAsync("Youth");
        var token = await CreateLinkAsync(first, "read");
        await CreateLinkAsync(first, "free_busy"); // the same calendar again
        await CreateLinkAsync(second, "read", embed: false); // no widget
        Assert.True((bool)(await GetAsync("/api/v1/embed/calendar", token))["poweredBy"]!);

        using (var refused = await PostLinkAsync(second, "read", embed: true))
        {
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, "plan_limit_reached");
            Assert.Contains("embedded_calendars", problem.ToString(), StringComparison.Ordinal);
        }

        // An expired link frees the place.
        var past = NodaTime.SystemClock.Instance.GetCurrentInstant() - NodaTime.Duration.FromMinutes(1);
        await _host.QueryAsync(db => db.ShareLinks.Where(l => l.CalendarId == first).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, past), Ct));
        await CreateLinkAsync(second, "read");
    }

    [Fact]
    public async Task Visitors_report_a_widget_to_the_operator()
    {
        var operatorEmail = ApiTestHost.UniqueEmail("operator");
        await StartAsync(s => s["Abuse:NotifyEmail"] = operatorEmail);
        var club = await _olga.CreateCalendarAsync("Club");
        var token = await CreateLinkAsync(club, "read");

        using (var invalid = await SendAsync(HttpMethod.Post, "/api/v1/embed/calendar/report", token, new { reason = "boring" }))
        {
            await ProblemResponse.AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var response = await SendAsync(HttpMethod.Post, "/api/v1/embed/calendar/report", token, new { reason = "phishing", message = " Fake bank ", contactEmail = "eve@example.test" }))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        var report = await _host.QueryAsync(db => db.AbuseReports.AsNoTracking().SingleAsync(Ct));
        Assert.Equal((club, AbuseReason.Phishing, "Fake bank", "eve@example.test"), (report.CalendarId, report.Reason, report.Message, report.ContactEmail));
        var mail = Assert.Single(await _host.EmailsToAsync(operatorEmail));
        Assert.Contains(report.ShareLinkId.ToString(), mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(token, mail.TextBody, StringComparison.Ordinal);
    }

    private async Task StartAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        _host = await ApiTestHost.StartAsync(postgres, configure);
        var email = ApiTestHost.UniqueEmail("olga");
        await _host.CreateUserAsync(email, displayName: "Olga");
        _olga = await _host.SignedInClientAsync(email);
        _clients.Add(_olga);
    }

    private Task<HttpResponseMessage> PostLinkAsync(Guid calendarId, string level, bool embed) =>
        _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{calendarId}/share-links", new { level, embed });

    /// <summary>The secret of a new share link.</summary>
    private async Task<string> CreateLinkAsync(Guid calendarId, string level, bool embed = true)
    {
        using var response = await PostLinkAsync(calendarId, level, embed);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var issued = await response.JsonAsync();
        Assert.Equal(embed, (bool)issued["shareLink"]!["embed"]!);
        return (string)issued["token"]!;
    }

    /// <summary>A request of a visitor: no session.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null)
    {
        var client = _host.CreateClient();
        _clients.Add(client);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Add("X-Share-Token", token);
        }

        return await client.SendJsonAsync(method, path, body);
    }

    private async Task<JsonNode> GetAsync(string path, string token)
    {
        using var response = await SendAsync(HttpMethod.Get, path, token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task RefusedAsync(string? token)
    {
        foreach (var path in new[] { "/api/v1/embed/calendar", November })
        {
            using var response = await SendAsync(HttpMethod.Get, path, token);
            await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        }
    }
}
