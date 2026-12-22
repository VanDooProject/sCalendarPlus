using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalenderPlus.Application.Digests;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Infrastructure.Jobs;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Jobs;

namespace SCalenderPlus.IntegrationTests.Digests;

/// <summary>
/// Digests set through the api and built by the worker's service on a clock of its own. Mia owns the calendar, Vic reads
/// it and gets the digest.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class DigestTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly MutableClock _clock = new();
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private JobTestHost _worker = null!;
    private HttpClient _mia = null!;
    private HttpClient _vic = null!;
    private Guid _vicId;
    private string _vicEmail = null!;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        string connection = null!;
        _host = await ApiTestHost.StartAsync(postgres, settings => connection = settings["ConnectionStrings:Default"]!);
        _worker = await JobTestHost.StartAsync(connection, _clock);
        (_, _mia, _) = await PersonAsync("mia");
        (_vicId, _vic, _vicEmail) = await PersonAsync("vic");
        _calendar = await _mia.CreateCalendarAsync("Club");
        await _host.GrantAsync(_calendar, _vicId, CalendarLevel.Read);
    }

    public async ValueTask DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _worker.DisposeAsync();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Lists_what_was_added_changed_and_removed()
    {
        var changed = await CreateAsync("Old name");
        var removed = await CreateAsync("Removed");
        await CreateAsync("Untouched");
        await SettleAsync(); // before the digest is turned on

        await SetDigestAsync("daily");
        await PatchAsync(changed, new { title = "Changed" });
        await DeleteAsync(removed);
        await CreateAsync("Added");
        await DeleteAsync(await CreateAsync("Came and went"));
        await CreateAsync("Own", _vic, await _vic.CreateCalendarAsync("Mine"));

        await NextDayAsync();
        var mail = Assert.Single(await SentAsync());
        Assert.Equal("What changed in your calendars", mail.Subject);
        var text = mail.TextBody;
        Assert.True(Position(text, "NEW") < Position(text, "• Added"));
        Assert.True(Position(text, "• Added") < Position(text, "CHANGED"));
        Assert.True(Position(text, "CHANGED") < Position(text, "• Changed"));
        Assert.True(Position(text, "• Changed") < Position(text, "CANCELLED OR DELETED"));
        Assert.True(Position(text, "CANCELLED OR DELETED") < Position(text, "• Removed"));
        Assert.Contains("· Club", text, StringComparison.Ordinal);
        Assert.All(["Untouched", "Came and went", "Own", "Old name"], title => Assert.DoesNotContain(title, text, StringComparison.Ordinal));

        await NextDayAsync(); // nothing new since
        Assert.Single(await SentAsync());
    }

    [Fact]
    public async Task Whoever_lost_access_gets_no_entry()
    {
        await SetDigestAsync("daily");
        var secret = await CreateAsync("Secret");
        await CreateAsync("Public");
        var deleted = await CreateAsync("Deleted secret");
        await _mia.SetOverridesAsync(secret, EventApi.User(_vicId, "free_busy"));
        await _mia.SetOverridesAsync(deleted, EventApi.User(_vicId, "none"));
        await _host.ExecuteSqlAsync($"UPDATE events SET created_at = created_at - interval '3 days' WHERE id = {deleted}");
        await DeleteAsync(deleted);

        await NextDayAsync();

        var text = Assert.Single(await SentAsync()).TextBody;
        Assert.Contains("Public", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ecret", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hidden_calendars_are_left_out_and_shared_events_are_in()
    {
        await SetDigestAsync("daily");
        await CreateAsync("Hidden");
        using (var hide = await _vic.SendJsonAsync(HttpMethod.Put, $"/api/v1/calendars/{_calendar}/prefs", new { hidden = true }, "*"))
        {
            Assert.True(hide.IsSuccessStatusCode, await hide.Content.ReadAsStringAsync(Ct));
        }

        var privateCalendar = await _mia.CreateCalendarAsync("Private");
        await CreateAsync("Not shared", calendar: privateCalendar);
        var shared = await CreateAsync("Shared", calendar: privateCalendar);
        await _host.QueryAsync(db =>
        {
            db.EventOverrides.Add(new EventOverrideEntry { Id = Guid.CreateVersion7(), EventId = shared, PrincipalType = PrincipalType.User, PrincipalId = _vicId, Level = EventLevel.Read, CreatedBy = _vicId });
            return db.SaveChangesAsync(Ct);
        });
        await _host.ExecuteSqlAsync($"UPDATE events SET has_overrides = true WHERE id = {shared}");

        await NextDayAsync();

        var text = Assert.Single(await SentAsync()).TextBody;
        Assert.Contains("• Shared", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Not shared", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_it_off_stops_it_and_the_app_list_stays_empty()
    {
        await SetDigestAsync("daily");
        await CreateAsync("One");
        await NextDayAsync();
        Assert.Single(await SentAsync());
        Assert.Equal(0, await _host.QueryAsync(db => db.Notifications.CountAsync(Ct)));

        await SetDigestAsync("off");
        await CreateAsync("Two");
        await NextDayAsync();
        Assert.Single(await SentAsync());
    }

    private static int Position(string text, string part)
    {
        var at = text.IndexOf(part, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{part} is missing in: {text}");
        return at;
    }

    /// <summary>Moves everything stored so far into the past.</summary>
    private Task<int> SettleAsync() => _host.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE events SET created_at = created_at - interval '3 days', updated_at = updated_at - interval '3 days'", Ct));

    private async Task NextDayAsync()
    {
        _clock.Advance(Duration.FromDays(1));
        await using var scope = _worker.Services.CreateAsyncScope();
        var digests = scope.ServiceProvider.GetRequiredService<DigestService>();
        await digests.EnqueueDueAsync(Ct);
        await digests.EnqueueDueAsync(Ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = await db.Set<Job>().Where(j => j.Type == BuildDigestJob.Type).ToListAsync(Ct);
        Assert.True(jobs.Count <= 1, "Queued twice.");
        db.RemoveRange(jobs);
        await db.SaveChangesAsync(Ct);
        await digests.BuildAsync(_vicId, Ct);
        await digests.BuildAsync(_vicId, Ct); // a repeated run sends nothing
    }

    private Task<IReadOnlyList<EmailMessage>> SentAsync() => _host.EmailsToAsync(_vicEmail);

    private async Task SetDigestAsync(string digest)
    {
        using var response = await _vic.SendJsonAsync(HttpMethod.Patch, "/api/v1/me/notifications", new { digest }, "*");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<Guid> CreateAsync(string title, HttpClient? client = null, Guid? calendar = null) =>
        await (client ?? _mia).CreateEventIdAsync(new { calendarId = calendar ?? _calendar, title, allDay = true, start = new { date = "2030-03-01" }, end = new { date = "2030-03-02" } });

    private async Task PatchAsync(Guid eventId, object body)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", body, "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task DeleteAsync(Guid eventId)
    {
        using var response = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{eventId}", null, "*");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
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
