using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Infrastructure.Jobs;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Jobs;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Reminders;

/// <summary>
/// Reminders set through the api and processed by the worker's services on a clock of their own. Mia (Berlin) owns the
/// calendar, Vic (New York, German) reads it.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class ReminderTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly MutableClock _clock = new();
    private readonly List<HttpClient> _clients = [];
    private ApiTestHost _host = null!;
    private JobTestHost _worker = null!;
    private HttpClient _mia = null!;
    private HttpClient _vic = null!;
    private Guid _vicId;
    private string _miaEmail = null!;
    private string _vicEmail = null!;
    private Guid _calendar;
    private string _connection = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, settings => _connection = settings["ConnectionStrings:Default"]!);
        _worker = await JobTestHost.StartAsync(_connection, _clock);
        (_, _mia, _miaEmail) = await PersonAsync("mia", "en", "Europe/Berlin");
        (_vicId, _vic, _vicEmail) = await PersonAsync("vic", "de", "America/New_York");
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
    public async Task Everyone_has_their_own_reminders()
    {
        var ev = await CreateAsync(Duration.FromHours(5));

        Assert.Equal((int[])[10, 60], await SetAsync(_mia, ev, 60, 10, 60));
        Assert.Empty(await GetAsync(_vic, ev));
        await SetAsync(_vic, ev, 0);
        Assert.Equal((int[])[10, 60], await GetAsync(_mia, ev));
        Assert.Empty(await SetAsync(_mia, ev));
        Assert.Equal((int[])[0], await GetAsync(_vic, ev));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(40_321)]
    [InlineData(1, 2, 3, 4, 5, 6)]
    public async Task Invalid_reminders_are_400(params int[] minutes)
    {
        var ev = await CreateAsync(Duration.FromHours(5));
        using var response = await PutAsync(_mia, ev, minutes);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    [Fact]
    public async Task Discreet_reminders_name_the_event_only_in_the_app()
    {
        await _worker.DisposeAsync();
        _worker = await JobTestHost.StartAsync(_connection, _clock, new Dictionary<string, string?> { ["Brand:DiscreetMessages"] = "true" });
        await SetAsync(_mia, await CreateAsync(Duration.FromHours(5)), 60);

        await PassAsync(Duration.FromHours(4));

        var mail = Assert.Single(await SentAsync(_miaEmail));
        Assert.Equal("Reminder", mail.Subject);
        Assert.DoesNotContain("Training", mail.TextBody + mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Reminder: Training", await _mia.GetStringAsync(new Uri("/api/v1/notifications", UriKind.Relative), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_due_reminder_is_sent_once_in_the_users_language()
    {
        var ev = await CreateAsync(Duration.FromHours(5));
        await SetAsync(_mia, ev, 60);
        await SetAsync(_vic, ev, 60);

        await PassAsync(Duration.FromMinutes(239));
        Assert.Empty(await SentAsync(_miaEmail));

        await PassAsync(Duration.FromMinutes(1));
        var mail = Assert.Single(await SentAsync(_miaEmail));
        Assert.Equal("Reminder: Training", mail.Subject);
        Assert.Contains("Open in calendar: https://", mail.TextBody, StringComparison.Ordinal);
        Assert.Equal("Erinnerung: Training", Assert.Single(await SentAsync(_vicEmail)).Subject);

        await PassAsync(Duration.FromMinutes(1));
        await PassAsync(Duration.FromHours(6));
        Assert.Single(await SentAsync(_miaEmail));
    }

    [Fact]
    public async Task Whoever_lost_access_gets_nothing()
    {
        var ev = await CreateAsync(Duration.FromHours(5));
        await SetAsync(_mia, ev, 60);
        await SetAsync(_vic, ev, 60);
        await _mia.SetOverridesAsync(ev, EventApi.User(_vicId, "free_busy")); // sees the time, but not what it is

        await PassAsync(Duration.FromHours(4));

        Assert.Single(await SentAsync(_miaEmail));
        Assert.Empty(await SentAsync(_vicEmail));
        using var refused = await PutAsync(_vic, ev, 5);
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
    }

    [Fact]
    public async Task Suspended_accounts_get_nothing()
    {
        var ev = await CreateAsync(Duration.FromHours(5));
        await SetAsync(_mia, ev, 60);
        await SetAsync(_vic, ev, 60);
        await using (var scope = _worker.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Where(u => u.Id == _vicId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.SuspendedAt, _clock.GetCurrentInstant()), Ct);
        }

        await PassAsync(Duration.FromHours(4));

        Assert.Single(await SentAsync(_miaEmail));
        Assert.Empty(await SentAsync(_vicEmail));
    }

    [Fact]
    public async Task Reminders_follow_a_moved_event_and_end_with_a_deleted_one()
    {
        var ev = await CreateAsync(Duration.FromHours(5));
        await SetAsync(_mia, ev, 60);
        await PatchAsync(ev, Duration.FromHours(8));

        await PassAsync(Duration.FromHours(4));
        Assert.Empty(await SentAsync(_miaEmail));
        await PassAsync(Duration.FromHours(3));
        Assert.Single(await SentAsync(_miaEmail));

        var deleted = await CreateAsync(Duration.FromHours(20));
        await SetAsync(_mia, deleted, 60);
        using (var response = await _mia.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{deleted}", null, "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        await PassAsync(Duration.FromHours(12));
        Assert.Single(await SentAsync(_miaEmail));
    }

    [Fact]
    public async Task After_an_outage_only_current_events_are_reminded_of_and_only_once()
    {
        var past = await CreateAsync(Duration.FromHours(2), "Past");
        var current = await CreateAsync(Duration.FromHours(5), "Current");
        await SetAsync(_mia, past, 60);
        await SetAsync(_mia, current, 60, 30);

        await PassAsync(Duration.FromMinutes(295)); // both reminders of "Current" are overdue

        Assert.Equal("Reminder: Current", Assert.Single(await SentAsync(_miaEmail)).Subject);
    }

    [Fact]
    public async Task A_series_reminds_of_every_occurrence_also_after_a_split()
    {
        var start = Start(Duration.FromHours(5));
        var (body, _) = await _mia.CreateEventAsync(Body("Training", start, recurrence: new { rrule = "FREQ=DAILY" }));
        var series = (Guid)body["id"]!;
        await SetAsync(_mia, series, 60);

        await PassAsync(Duration.FromHours(4));
        await PassAsync(Duration.FromDays(1));
        Assert.Equal(2, (await SentAsync(_miaEmail)).Count);

        var third = start.Plus(Duration.FromDays(2));
        using var split = await _mia.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{series}/split", new { recurrenceId = InstantPattern.General.Format(third), title = "Later" }, "*");
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync(Ct));
        await PassAsync(Duration.FromDays(1));

        Assert.Equal(["Reminder: Later", "Reminder: Training", "Reminder: Training"], (await SentAsync(_miaEmail)).Select(m => m.Subject).Order());
    }

    [Fact]
    public async Task All_day_reminders_follow_the_users_time_zone()
    {
        var day = _clock.GetCurrentInstant().InUtc().Date.PlusDays(5);
        var ev = await _mia.CreateEventIdAsync(EventApi.AllDay(_calendar, start: Iso(day), end: Iso(day.PlusDays(1))));
        await SetAsync(_mia, ev, -540);
        Assert.Equal(day.At(new LocalTime(9, 0)).InZoneLeniently(DateTimeZoneProviders.Tzdb["Europe/Berlin"]).ToInstant(), await NextAsync(ev));

        using (var patch = await _mia.SendJsonAsync(HttpMethod.Patch, "/api/v1/me", new { timeZone = "Asia/Tokyo" }, "*"))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        await PassAsync(Duration.FromSeconds(1));
        Assert.Equal(day.At(new LocalTime(9, 0)).InZoneLeniently(DateTimeZoneProviders.Tzdb["Asia/Tokyo"]).ToInstant(), await NextAsync(ev));
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    /// <summary>A whole second, so occurrences and reminders are due exactly when the clock gets there.</summary>
    private Instant Start(Duration fromNow) => Instant.FromUnixTimeSeconds((_clock.GetCurrentInstant() + fromNow).ToUnixTimeSeconds());

    private object Body(string title, Instant start, object? recurrence = null)
    {
        string Local(Instant at) => LocalDateTimePattern.GeneralIso.Format(at.InUtc().LocalDateTime);
        return new { calendarId = _calendar, title, start = new { dateTime = Local(start), timeZone = "UTC" }, end = new { dateTime = Local(start + Duration.FromHours(1)) }, recurrence };
    }

    private Task<Guid> CreateAsync(Duration fromNow, string title = "Training") => _mia.CreateEventIdAsync(Body(title, Start(fromNow)));

    private async Task PatchAsync(Guid eventId, Duration fromNow)
    {
        var start = Start(fromNow);
        string Local(Instant at) => LocalDateTimePattern.GeneralIso.Format(at.InUtc().LocalDateTime);
        using var response = await _mia.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", new { start = new { dateTime = Local(start), timeZone = "UTC" }, end = new { dateTime = Local(start + Duration.FromHours(1)) } }, "*");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>Advances the worker's clock, ticks, and runs every queued <c>reminder.process</c> job (emails stay queued).</summary>
    private async Task PassAsync(Duration duration)
    {
        _clock.Advance(duration);
        await using var scope = _worker.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReminderService>().EnqueueDueAsync(Ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var job in await db.Set<Job>().Where(j => j.Type == ProcessRemindersJob.Type).OrderBy(j => j.Id).ToListAsync(Ct))
        {
            await using var run = _worker.Services.CreateAsyncScope();
            await run.ServiceProvider.GetRequiredService<ReminderService>().ProcessAsync(JsonSerializer.Deserialize<ProcessRemindersJob>(job.Payload, JobContext.PayloadJson)!.EventId, Ct);
            db.Remove(job);
        }

        await db.SaveChangesAsync(Ct);
    }

    private Task<IReadOnlyList<EmailMessage>> SentAsync(string email) => _host.EmailsToAsync(email);

    private Task<Instant?> NextAsync(Guid eventId) =>
        _host.QueryAsync(db => db.EventReminders.Where(r => r.EventId == eventId).Select(r => r.NextFireAt).SingleAsync(Ct));

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid eventId, params int[] minutesBefore) =>
        client.SendJsonAsync(HttpMethod.Put, $"/api/v1/events/{eventId}/reminders", new { minutesBefore });

    private static async Task<int[]> SetAsync(HttpClient client, Guid eventId, params int[] minutesBefore)
    {
        using var response = await PutAsync(client, eventId, minutesBefore);
        return await MinutesAsync(response);
    }

    private static async Task<int[]> GetAsync(HttpClient client, Guid eventId)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/events/{eventId}/reminders", UriKind.Relative), Ct);
        return await MinutesAsync(response);
    }

    private static async Task<int[]> MinutesAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return [.. (await response.JsonAsync())["minutesBefore"]!.AsArray().Select(m => (int)m!)];
    }

    private async Task<(Guid Id, HttpClient Client, string Email)> PersonAsync(string name, string locale, string timeZone)
    {
        var email = ApiTestHost.UniqueEmail(name);
        var id = await _host.CreateUserAsync(email, displayName: name);
        await _host.ExecuteSqlAsync($"UPDATE users SET locale = {locale}, time_zone = {timeZone} WHERE id = {id}");
        var client = await _host.SignedInClientAsync(email);
        _clients.Add(client);
        return (id, client, email);
    }
}
