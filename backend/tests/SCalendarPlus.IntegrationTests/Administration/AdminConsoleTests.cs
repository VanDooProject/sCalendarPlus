using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Infrastructure.Identity;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Feeds;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Administration;

/// <summary>
/// The admin console: suspension, abuse reports with takedown, and feature switches. Who may call it is covered by
/// the authorization matrix. Setup: Ada is the admin; Sam owns the calendar "Club" with a public share link.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class AdminConsoleTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string[] _readScopes = ["calendars:read"];

    private readonly string _samEmail = ApiTestHost.UniqueEmail("sam");
    private ApiTestHost _host = null!;
    private HttpClient _ada = null!;
    private HttpClient _sam = null!;
    private Guid _adaId;
    private Guid _samId;
    private Guid _club;
    private JsonNode _link = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, settings =>
        {
            settings["Features:ics_import"] = "false";
            settings["Abuse:NotifyEmail"] = "abuse@example.test";
            settings["RateLimiting:AbuseReport:PermitLimit"] = "100";
        });
        (_adaId, _ada) = await AdminAsync();
        _samId = await _host.CreateUserAsync(_samEmail, displayName: "Sam 100%");
        _sam = await _host.SignedInClientAsync(_samEmail);
        _club = await _sam.CreateCalendarAsync("Club");
        _link = await CreateLinkAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _ada.Dispose();
        _sam.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Suspending_ends_sign_in_sessions_feeds_and_share_links_until_it_is_lifted()
    {
        var feed = FeedApi.PathOf(await _sam.CreateFeedTokenAsync());
        var shared = FeedApi.PathOf(_link);
        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(feed)); // fills the feed cache, which must not answer later
        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(shared));
        var stampBefore = (await _host.FindUserAsync(_samEmail)).SecurityStamp;

        var suspended = await SendAsync(HttpMethod.Post, $"/users/{_samId}/suspend", new { reason = "Spam calendars" });
        Assert.Equal("Spam calendars", (string)suspended["suspensionReason"]!);
        Assert.NotEqual(stampBefore, (await _host.FindUserAsync(_samEmail)).SecurityStamp);

        using (var login = await ApiTestHost.LoginAsync(_host.CreateClient(), _samEmail))
        {
            await ProblemResponse.AssertProblemAsync(login, HttpStatusCode.Forbidden, ErrorCodes.AccountSuspended);
        }

        // Without the password nobody learns about the suspension.
        using (var wrong = await ApiTestHost.LoginAsync(_host.CreateClient(), _samEmail, "wrong password 123"))
        {
            await ProblemResponse.AssertProblemAsync(wrong, HttpStatusCode.Unauthorized, ErrorCodes.InvalidCredentials);
        }

        Assert.Equal(1, (await _host.FindUserAsync(_samEmail)).AccessFailedCount);
        Assert.Equal(HttpStatusCode.NotFound, await FeedStatusAsync(feed));
        Assert.Equal(HttpStatusCode.NotFound, await FeedStatusAsync(shared));

        // Again: keeps the first reason.
        var again = await SendAsync(HttpMethod.Post, $"/users/{_samId}/suspend", new { reason = "Other" });
        Assert.Equal("Spam calendars", (string)again["suspensionReason"]!);
        var listed = await GetAsync("/users?suspended=true");
        Assert.Equal(_samId, (Guid)Assert.Single(listed["items"]!.AsArray())!["id"]!);

        await SendAsync(HttpMethod.Post, $"/users/{_samId}/unsuspend");
        using var restored = await _host.SignedInClientAsync(_samEmail);
        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(feed));
        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(shared));
        var audit = await _host.AuditEventsAsync(_samId);
        Assert.Equal(_adaId, Assert.Single(audit, a => a.Action == "user.suspended").ActorUserId);
        Assert.Single(audit, a => a.Action == "user.unsuspended");
    }

    [Fact]
    public async Task Suspending_stops_api_tokens_and_app_passwords_until_it_is_lifted()
    {
        using var token = await _sam.SendJsonAsync(HttpMethod.Post, "/api/v1/api-tokens", new { name = "Script", scopes = _readScopes });
        using var api = _host.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)(await token.Content.ReadFromJsonAsync<JsonObject>(Ct))!["token"]!);
        using var issued = await _sam.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Phone" });
        var password = (string)(await issued.Content.ReadFromJsonAsync<JsonObject>(Ct))!["password"]!;
        using var phone = _host.CreateClient();
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_samEmail}:{password}")));
        async Task<HttpStatusCode> PhoneAsync()
        {
            using var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), "/dav/");
            using var response = await phone.SendAsync(request, Ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(new Uri("/api/v1/calendars", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MultiStatus, await PhoneAsync());

        await SendAsync(HttpMethod.Post, $"/users/{_samId}/suspend", new { reason = "Spam" });
        using (var refused = await api.GetAsync(new Uri("/api/v1/calendars", UriKind.Relative), Ct))
        {
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Forbidden, ErrorCodes.AccountSuspended);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await PhoneAsync());

        await SendAsync(HttpMethod.Post, $"/users/{_samId}/unsuspend");
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(new Uri("/api/v1/calendars", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MultiStatus, await PhoneAsync());
    }

    [Fact]
    public async Task Suspended_users_cannot_finish_the_second_step()
    {
        var email = ApiTestHost.UniqueEmail("tom");
        var (id, secret) = await TwoFactorUserAsync(email);
        using var client = _host.CreateClient();
        using (var first = await ApiTestHost.LoginAsync(client, email))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        await SendAsync(HttpMethod.Post, $"/users/{id}/suspend", new { reason = "Spam" });

        using var second = await client.PostAsJsonAsync("/api/v1/auth/login/2fa", new { code = Totp.Compute(secret) }, Ct);
        await ProblemResponse.AssertProblemAsync(second, HttpStatusCode.Forbidden, ErrorCodes.AccountSuspended);
    }

    [Fact]
    public async Task Admins_cannot_be_suspended_and_lose_access_as_soon_as_the_role_is_gone()
    {
        var (otherId, other) = await AdminAsync();
        using var _ = other;
        using (var refused = await _ada.SendJsonAsync(HttpMethod.Post, $"/api/v1/admin/users/{otherId}/suspend", new { reason = "No" }))
        {
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        }

        await SetAdminAsync(otherId, false);
        using var gone = await other.GetAsync(new Uri("/api/v1/admin/overview", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(gone, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Users_are_searched_literally_and_paged_newest_first()
    {
        var found = await GetAsync("/users?search=100%25");
        Assert.Equal(_samId, (Guid)Assert.Single(found["items"]!.AsArray())!["id"]!);
        Assert.Empty((await GetAsync("/users?search=S_m"))["items"]!.AsArray());

        var first = await GetAsync("/users?limit=1");
        Assert.Equal(_samId, (Guid)first["items"]![0]!["id"]!);
        var second = await GetAsync($"/users?limit=1&cursor={first["nextCursor"]}");
        Assert.Equal(_adaId, (Guid)second["items"]![0]!["id"]!);
        Assert.Null(second["nextCursor"]);

        var details = await GetAsync($"/users/{_samId}");
        Assert.Equal((1, 0, 0, 1), ((int)details["calendars"]!, (int)details["ownedGroups"]!, (int)details["memberships"]!, (int)details["activeShareLinks"]!));
        var overview = await GetAsync("/overview");
        Assert.Equal((2, 2, 0, 0), ((int)overview["users"]!, (int)overview["newUsers"]!, (int)overview["suspendedUsers"]!, (int)overview["openAbuseReports"]!));
    }

    [Fact]
    public async Task Takedown_revokes_the_link_closes_all_its_reports_and_drops_personal_data()
    {
        await ReportAsync((string)_link["url"]!, "phishing", "Links to a fake bank", "rita@example.test");
        await ReportAsync((string)_link["webcalUrl"]!, "spam");
        await ReportAsync($"https://app.example.test/embed/calendar?lang=de&view=agenda#{_link["token"]}", "spam");
        var other = await CreateLinkAsync();
        await ReportAsync((string)other["url"]!, "other");

        var open = (await GetAsync("/abuse-reports"))["items"]!.AsArray();
        Assert.Equal(4, open.Count);

        // One email per reported link, without anything from the report.
        var emails = await _host.EmailsToAsync("abuse@example.test");
        Assert.Equal(2, emails.Count);
        Assert.All(emails, e => Assert.Contains("/admin/reports", e.TextBody, StringComparison.Ordinal));
        Assert.DoesNotContain(emails, e => e.TextBody.Contains("rita", StringComparison.Ordinal) || e.TextBody.Contains("Club", StringComparison.Ordinal));
        Assert.Equal(("phishing", "Links to a fake bank", "rita@example.test"), ((string)open[0]!["reason"]!, (string)open[0]!["details"]!, (string)open[0]!["reporterEmail"]!));
        Assert.Equal(("Club", true, _samId), ((string)open[0]!["calendarName"]!, (bool)open[0]!["linkActive"]!, (Guid)open[0]!["creator"]!["id"]!));
        Assert.DoesNotContain((string)_link["token"]!, open.ToJsonString(), StringComparison.Ordinal);
        var id = (Guid)open[0]!["id"]!;

        using (var withoutNote = await _ada.SendJsonAsync(HttpMethod.Post, $"/api/v1/admin/abuse-reports/{id}/resolve", new { resolution = "taken_down" }))
        {
            await ProblemResponse.AssertProblemAsync(withoutNote, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }

        var resolved = await SendAsync(HttpMethod.Post, $"/abuse-reports/{id}/resolve", new { resolution = "taken_down", note = "Phishing" });
        Assert.Equal(("taken_down", "Phishing", false), ((string)resolved["resolution"]!, (string)resolved["note"]!, (bool)resolved["linkActive"]!));
        Assert.Equal(HttpStatusCode.NotFound, await FeedStatusAsync(FeedApi.PathOf(_link)));
        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(FeedApi.PathOf(other)));
        Assert.Single((await GetAsync("/abuse-reports"))["items"]!.AsArray());
        var closed = await _host.QueryAsync(db => db.AbuseReports.AsNoTracking().Where(r => r.ResolvedAt != null).ToListAsync(Ct));
        Assert.Equal(3, closed.Count);
        Assert.All(closed, r => Assert.True(r is { Details: null, ReporterEmail: null } && r.ResolvedBy == _adaId));
        Assert.Contains(await _host.AuditEventsAsync("calendar", _club), a => a.Action == "calendar.share_link.taken_down");

        using var again = await _ada.SendJsonAsync(HttpMethod.Post, $"/api/v1/admin/abuse-reports/{id}/resolve", new { resolution = "dismissed" });
        await ProblemResponse.AssertProblemAsync(again, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        using var revoked = await PostReportAsync((string)_link["url"]!, "spam");
        await ProblemResponse.AssertProblemAsync(revoked, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Reports_need_an_existing_link_and_stop_at_the_limit_per_link()
    {
        foreach (var url in new[] { "https://example.test/ical/v1/s/unknown.ics", "javascript:alert(1)", new Uri((string)_link["url"]!).ToString() + "/x" })
        {
            using var response = await PostReportAsync(url, "spam");
            await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        }

        using (var reason = await PostReportAsync((string)_link["url"]!, "boring"))
        {
            await ProblemResponse.AssertProblemAsync(reason, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }

        for (var i = 0; i < AbuseReportService.MaxOpenPerTarget + 2; i++)
        {
            await ReportAsync((string)_link["url"]!, "spam");
        }

        Assert.Equal(AbuseReportService.MaxOpenPerTarget, await _host.QueryAsync(db => db.AbuseReports.CountAsync(Ct)));
    }

    [Fact]
    public async Task Takedown_switches_a_booking_page_off_for_good()
    {
        var page = await CreatePageAsync("Win a phone");
        var other = await CreatePageAsync("Consultation");
        var slug = (string)page["slug"]!;
        await ReportAsync((string)page["url"]!, "phishing", "Asks for card numbers", "rita@example.test");
        await ReportAsync((string)page["embedUrl"]! + "?lang=de#top", "spam");
        await ReportAsync((string)other["url"]! + "/", "other");

        var open = (await GetAsync("/abuse-reports"))["items"]!.AsArray();
        Assert.Equal(3, open.Count);
        var report = open[0]!;
        Assert.Equal(
            ("Club", true, _samId, (Guid)page["id"]!, "Win a phone", (string)page["url"]!),
            ((string)report["calendarName"]!, (bool)report["linkActive"]!, (Guid)report["creator"]!["id"]!, (Guid)report["bookingPage"]!["id"]!, (string)report["bookingPage"]!["title"]!, (string)report["bookingPage"]!["url"]!));
        var emails = await _host.EmailsToAsync("abuse@example.test");
        Assert.Equal(2, emails.Count); // one per page
        Assert.All(emails, e => Assert.Contains("booking page", e.TextBody, StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.OK, await PublicPageStatusAsync(slug));
        var resolved = await SendAsync(HttpMethod.Post, $"/abuse-reports/{(Guid)report["id"]!}/resolve", new { resolution = "taken_down", note = "Phishing" });
        Assert.Equal(("taken_down", false), ((string)resolved["resolution"]!, (bool)resolved["linkActive"]!));
        Assert.Equal(HttpStatusCode.NotFound, await PublicPageStatusAsync(slug));
        Assert.Equal(HttpStatusCode.OK, await PublicPageStatusAsync((string)other["slug"]!));
        Assert.Single((await GetAsync("/abuse-reports"))["items"]!.AsArray());
        var closed = await _host.QueryAsync(db => db.AbuseReports.AsNoTracking().Where(r => r.ResolvedAt != null).ToListAsync(Ct));
        Assert.Equal(2, closed.Count);
        Assert.All(closed, r => Assert.True(r is { Details: null, ReporterEmail: null }));
        Assert.Contains(await _host.AuditEventsAsync("booking_page", (Guid)page["id"]!), a => a.Action == "booking_page.taken_down");

        // Sam sees it, and neither switching the page on nor a new address brings it back.
        using (var saved = await _sam.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{(Guid)page["id"]!}", PageSettings("Win a phone", slug + "-2"), "*"))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var body = await saved.Content.ReadFromJsonAsync<JsonNode>(Ct);
            Assert.True((bool)body!["active"]!);
            Assert.NotNull(body["takenDownAt"]);
        }

        Assert.Equal(HttpStatusCode.NotFound, await PublicPageStatusAsync(slug + "-2"));
        using var again = await PostReportAsync($"https://app.example.test/book/{slug}-2", "spam");
        await ProblemResponse.AssertProblemAsync(again, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Reports_about_a_booking_page_go_with_it()
    {
        var page = await CreatePageAsync("Consultation");
        await ReportAsync((string)page["url"]!, "spam");

        using var deleted = await _sam.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{(Guid)page["id"]!}", null, "*");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await GetAsync("/abuse-reports"))["items"]!.AsArray());
    }

    [Fact]
    public async Task Switched_off_features_are_refused_and_the_deployment_wins_over_the_switch()
    {
        var features = (await GetAsync("/features"))["items"]!.AsArray();
        Assert.Equal(
            ["sign_up True False", "share_links True False", "ics_import False True"],
            features.Select(f => $"{f!["key"]} {(bool)f["enabled"]!} {(bool)f["locked"]!}"));

        await SendAsync(HttpMethod.Put, "/features/sign_up", new { enabled = false });
        await SendAsync(HttpMethod.Put, "/features/share_links", new { enabled = false });
        using (var register = await _host.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new { email = ApiTestHost.UniqueEmail(), password = ApiTestHost.Password, displayName = "New" }, Ct))
        {
            await ProblemResponse.AssertProblemAsync(register, HttpStatusCode.Forbidden, ErrorCodes.FeatureDisabled);
        }

        using (var link = await _sam.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{_club}/share-links", new { level = "read" }))
        {
            await ProblemResponse.AssertProblemAsync(link, HttpStatusCode.Forbidden, ErrorCodes.FeatureDisabled);
        }

        Assert.Equal(HttpStatusCode.OK, await FeedStatusAsync(FeedApi.PathOf(_link))); // existing links keep working
        using (var locked = await _ada.SendJsonAsync(HttpMethod.Put, "/api/v1/admin/features/ics_import", new { enabled = true }))
        {
            await ProblemResponse.AssertProblemAsync(locked, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        }

        using (var unknown = await _ada.SendJsonAsync(HttpMethod.Put, "/api/v1/admin/features/nope", new { enabled = true }))
        {
            await ProblemResponse.AssertProblemAsync(unknown, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        }

        await SendAsync(HttpMethod.Put, "/features/share_links", new { enabled = true });
        await CreateLinkAsync();
    }

    private async Task<HttpStatusCode> FeedStatusAsync(string path)
    {
        using var response = await _host.GetFeedAsync(path);
        return response.StatusCode;
    }

    private async Task<JsonNode> CreateLinkAsync()
    {
        using var response = await _sam.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{_club}/share-links", new { level = "read" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
    }

    private static object PageSettings(string title, string? slug = null, Guid? calendarId = null) => new
    {
        calendarId,
        title,
        slug,
        timeZone = "Europe/Berlin",
        durationMinutes = 60,
        weeklyHours = new[] { new { day = "monday", start = "08:00", end = "18:00" } },
        fields = Array.Empty<object>(),
    };

    private async Task<JsonNode> CreatePageAsync(string title)
    {
        using var response = await _sam.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", PageSettings(title, calendarId: _club));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
    }

    private async Task<HttpStatusCode> PublicPageStatusAsync(string slug)
    {
        using var client = _host.CreateClient();
        using var response = await client.GetAsync(new Uri($"/api/v1/public/booking-pages/{slug}", UriKind.Relative), Ct);
        return response.StatusCode;
    }

    private Task<HttpResponseMessage> PostReportAsync(string url, string reason, string? details = null, string? email = null) =>
        _host.CreateClient().PostAsJsonAsync("/api/v1/abuse-reports", new { url, reason, details, email }, Ct);

    private async Task ReportAsync(string url, string reason, string? details = null, string? email = null)
    {
        using var response = await PostReportAsync(url, reason, details, email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private async Task<JsonNode> GetAsync(string path) =>
        JsonNode.Parse(await _ada.GetStringAsync(new Uri("/api/v1/admin" + path, UriKind.Relative), Ct))!;

    private async Task<JsonNode> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var response = await _ada.SendJsonAsync(method, "/api/v1/admin" + path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonNode.Parse(text)!;
    }

    private async Task<(Guid Id, string Secret)> TwoFactorUserAsync(string email)
    {
        var id = await _host.CreateUserAsync(email);
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        await users.ResetAuthenticatorKeyAsync(user);
        await users.SetTwoFactorEnabledAsync(user, true);
        return (id, (await users.GetAuthenticatorKeyAsync(user))!);
    }

    private async Task<(Guid Id, HttpClient Client)> AdminAsync()
    {
        var email = ApiTestHost.UniqueEmail("ada");
        var (id, secret) = await TwoFactorUserAsync(email);
        await SetAdminAsync(id, true);
        var client = await _host.SignedInClientAsync(email);
        using var second = await client.PostAsJsonAsync("/api/v1/auth/login/2fa", new { code = Totp.Compute(secret) }, Ct);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        return (id, client);
    }

    private Task<int> SetAdminAsync(Guid id, bool admin) =>
        _host.QueryAsync(db => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsAdmin, admin), Ct));
}
