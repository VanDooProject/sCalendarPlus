using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Notifications;

/// <summary>The app's notification list and the email settings per type. Mia owns the calendar, Vic reads it.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class NotificationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string List = "/api/v1/notifications";

    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private HttpClient _mia = null!;
    private HttpClient _vic = null!;
    private Guid _miaId;
    private Guid _vicId;
    private string _vicEmail = null!;
    private Guid _event;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres);
        (_miaId, _mia, _) = await PersonAsync("mia");
        (_vicId, _vic, _vicEmail) = await PersonAsync("vic");
        var calendar = await _mia.CreateCalendarAsync("Club");
        await _host.GrantAsync(calendar, _vicId, CalendarLevel.Read);
        _event = await _mia.CreateEventIdAsync(EventApi.AllDay(calendar, start: "2027-03-01", end: "2027-03-02"));
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Lists_newest_first_in_pages_and_marks_as_read()
    {
        await NotifyAsync(_vicId, "One");
        await NotifyAsync(_vicId, "Two");
        await NotifyAsync(_vicId, "Three");
        await NotifyAsync(_miaId, "Hers");

        var first = await GetAsync(_vic, "?limit=2");
        Assert.Equal(["Three", "Two"], Titles(first));
        Assert.Equal(3, (int)first["unread"]!);
        Assert.Equal("/calendar?view=day", (string?)first["items"]![0]!["link"]);
        Assert.Equal("a\nb", (string?)first["items"]![0]!["text"]);
        Assert.Equal(["One"], Titles(await GetAsync(_vic, $"?limit=2&cursor={first["nextCursor"]}")));

        var hers = (string)(await GetAsync(_mia))["items"]![0]!["id"]!;
        await ReadAsync(_vic, new { ids = new[] { (string)first["items"]![0]!["id"]!, hers } });
        Assert.Equal(2, (int)(await GetAsync(_vic))["unread"]!);
        Assert.Equal(1, (int)(await GetAsync(_mia))["unread"]!);

        await NotifyAsync(_vicId, "Four");
        await ReadAsync(_vic, new { upTo = (string)first["items"]![0]!["id"]! });
        var after = await GetAsync(_vic);
        Assert.Equal(1, (int)after["unread"]!); // arrived after the list was shown
        Assert.False((bool)after["items"]![0]!["read"]!);

        using var both = await _vic.SendJsonAsync(HttpMethod.Post, $"{List}/read", new { });
        await ProblemResponse.AssertProblemAsync(both, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Hides_events_the_user_can_no_longer_read()
    {
        await NotifyAsync(_vicId, "About the event", _event);
        await NotifyAsync(_miaId, "About the event", _event);
        Assert.Equal(["About the event"], Titles(await GetAsync(_vic)));

        await _mia.SetOverridesAsync(_event, EventApi.User(_vicId, "free_busy"));
        var hidden = await GetAsync(_vic);
        Assert.Empty(Titles(hidden));
        Assert.Equal(0, (int)hidden["unread"]!);

        using var deleted = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{_event}", null, "*");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(Titles(await GetAsync(_mia)));
    }

    [Fact]
    public async Task Email_can_be_turned_off_per_type_and_the_list_keeps_everything()
    {
        await NotifyAsync(_vicId, "First");
        var types = await SetAsync(new { type = "event_reminder", email = false });
        Assert.False((bool)types.Single(t => (string?)t!["type"] == "event_reminder")!["email"]!);
        Assert.Equal("on", (string?)types.Single(t => (string?)t!["type"] == "event_reminder")!["telegram"]);
        await NotifyAsync(_vicId, "Second");
        await SetAsync(new { type = "event_reminder", telegram = "silent" }); // leaves email alone
        await NotifyAsync(_vicId, "Third");

        Assert.Equal(["First"], (await _host.EmailsToAsync(_vicEmail)).Select(m => m.Subject));
        Assert.Equal(["Third", "Second", "First"], Titles(await GetAsync(_vic)));

        using var invite = await PatchAsync(new { type = "group_invite", email = false });
        await ProblemResponse.AssertProblemAsync(invite, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Group_invites_are_listed_but_mailed_once()
    {
        var group = await _mia.CreateGroupAsync("Lions");
        using var response = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/groups/{group}/invites", new { email = _vicEmail, role = "member" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));

        var item = Assert.Single((await GetAsync(_vic))["items"]!.AsArray());
        Assert.Equal("group_invite", (string?)item!["type"]);
        Assert.StartsWith("/invite?token=", (string?)item["link"], StringComparison.Ordinal);
        Assert.Single(await _host.EmailsToAsync(_vicEmail));
    }

    [Fact]
    public async Task Old_notifications_are_deleted()
    {
        await NotifyAsync(_vicId, "Old");
        await _host.ExecuteSqlAsync($"UPDATE notifications SET created_at = now() - interval '91 days'");
        await NotifyAsync(_vicId, "New");

        await using var scope = _host.Api.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<NotificationService>().TrimAsync(Ct));
        Assert.Equal(["New"], Titles(await GetAsync(_vic)));
    }

    [Fact]
    public async Task Digest_is_off_by_default_and_daily_needs_a_paid_plan()
    {
        Assert.Equal("off", await DigestAsync(null));
        Assert.Equal("daily", await DigestAsync("daily")); // self-host has everything
        Assert.Equal("off", await DigestAsync("off"));
        using var unknown = await _vic.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { digest = "hourly" }, "*");
        await ProblemResponse.AssertProblemAsync(unknown, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);

        await using var saas = await ApiTestHost.StartAsync(postgres, s =>
        {
            s["Billing:Provider"] = "stripe";
            s["Plans:TrialDays"] = "0";
        });
        var email = ApiTestHost.UniqueEmail();
        await saas.CreateUserAsync(email);
        using var free = await saas.SignedInClientAsync(email);
        using var refused = await free.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { digest = "daily" }, "*");
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.PaymentRequired, ErrorCodes.FeatureNotInPlan);
        using var weekly = await free.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { digest = "weekly" }, "*");
        Assert.Equal(HttpStatusCode.OK, weekly.StatusCode);
    }

    private async Task<string?> DigestAsync(string? digest)
    {
        using var response = await _vic.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { digest }, "*");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (string?)(await response.JsonAsync())["digest"];
    }

    private async Task NotifyAsync(Guid userId, string title, Guid? eventId = null)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IUserNotifier>().QueueAsync(
            [userId],
            NotificationType.EventReminder,
            _ => new EmailTemplate(new BrandOptions(), title, ["a", "b"], new EmailAction("Open", new Uri("https://app.example.test/calendar?view=day"))),
            new NotificationSubject(EventId: eventId),
            Ct);
        await scope.ServiceProvider.GetRequiredService<IAppDbContext>().SaveChangesAsync(Ct);
    }

    private static string?[] Titles(JsonNode list) => [.. list["items"]!.AsArray().Select(i => (string?)i!["title"])];

    private static async Task<JsonNode> GetAsync(HttpClient client, string query = "")
    {
        using var response = await client.GetAsync(new Uri(List + query, UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private static async Task ReadAsync(HttpClient client, object body)
    {
        using var response = await client.SendJsonAsync(HttpMethod.Post, $"{List}/read", body);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private Task<HttpResponseMessage> PatchAsync(object type) =>
        _vic.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { types = new[] { type } }, "*");

    private async Task<JsonArray> SetAsync(object type)
    {
        using var response = await PatchAsync(type);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["types"]!.AsArray();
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
