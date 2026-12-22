using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Infrastructure.Jobs;
using SCalenderPlus.Infrastructure.Persistence;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.CalDav;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;
using CalDavClient = SCalenderPlus.IntegrationTests.CalDav.CalDavClient;

namespace SCalenderPlus.IntegrationTests.Bookings;

/// <summary>
/// Appointments stored only in a remote calendar (docs/architecture/booking.md §6), against our own CalDAV server in
/// a second host. Olga's page is open 08:00–18:00 Berlin; <see cref="Day"/> is a week ahead.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class RemoteBookingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
    private static readonly string[] _weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
    private readonly MutableClock _clock = new();
    private ApiTestHost _remote = null!;
    private RemoteServer _server = null!;
    private HttpClient _remoteWeb = null!;
    private Guid _remoteCalendar;
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _guest = null!;
    private Guid _calendar;
    private Guid _link;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LocalDate Day => _clock.GetCurrentInstant().InZone(_berlin).Date.PlusDays(7);

    public async ValueTask InitializeAsync()
    {
        _remote = await ApiTestHost.StartAsync(postgres);
        _server = new RemoteServer(_remote);
        var email = ApiTestHost.UniqueEmail("remote");
        var remoteUser = await _remote.CreateUserAsync(email);
        _remoteWeb = await _remote.SignedInClientAsync(email);
        _remoteCalendar = await _remoteWeb.CreateCalendarAsync("Work");
        using var issued = await _remoteWeb.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Client" });
        var password = (string)(await issued.JsonAsync())["password"]!;
        string url;
        var (dav, _) = await CalDavClient.ConnectAsync(_remote, _remoteWeb, remoteUser, email);
        using (dav)
        {
            url = $"https://localhost{dav.Calendar(_remoteCalendar)}";
        }

        _host = await ApiTestHost.StartAsync(postgres, services: s =>
        {
            s.AddSingleton<IClock>(_clock);
            s.Replace(ServiceDescriptor.Singleton<IDavTransport>(_server));
        });
        var olgaEmail = ApiTestHost.UniqueEmail("olga");
        var olgaId = await _host.CreateUserAsync(olgaEmail, displayName: "olga");
        _olga = await _host.SignedInClientAsync(olgaEmail);
        _calendar = await _olga.CreateCalendarAsync();
        _guest = _host.CreateClient();
        _link = await SeedLinkAsync(olgaId, email, password, url);
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _guest.Dispose();
        _remoteWeb.Dispose();
        _server.Dispose();
        await _host.DisposeAsync();
        await _remote.DisposeAsync();
    }

    [Fact]
    public async Task The_guests_data_is_only_in_the_remote_calendar()
    {
        var page = await CreatePageAsync(new { location = "Room 1" });

        var created = await BookedAsync(page, "09:00");

        Assert.Equal("Mia Guest", (string?)created["booking"]!["name"]);
        var ev = Assert.Single(await RemoteEventsAsync());
        Assert.Equal(("First call: Mia Guest", "Room 1"), (ev.Title, ev.Location));
        Assert.Contains("guest@example.com", ev.Description, StringComparison.Ordinal);
        Assert.Contains("Very private", ev.Description, StringComparison.Ordinal);
        Assert.Equal(At("09:00"), ev.StartUtc);

        var row = Assert.Single(await _host.QueryAsync(db => db.Bookings.AsNoTracking().ToListAsync(Ct)));
        Assert.Equal(("", null, 0, null), (row.Name, row.Email, row.Answers.Items.Count, row.EventId));
        Assert.Equal(0, await _host.QueryAsync(db => db.Events.CountAsync(Ct)));
        var jobs = await _host.QueryAsync(db => db.Set<Job>().AsNoTracking().Where(j => j.Type == RemoteBookingCleanupHandler.JobType).Select(j => j.Payload).ToListAsync(Ct));
        var audit = await _host.AuditEventsAsync("booking", row.Id);
        Assert.DoesNotContain("Mia", string.Join('\n', jobs) + JsonSerializer.Serialize(audit.Select(a => new { a.Before, a.After })), StringComparison.Ordinal);

        var listed = Assert.Single(await BookingsAsync(page))!;
        Assert.True((bool)listed["remoteOnly"]!);
        Assert.Equal("", (string?)listed["name"]);
        Assert.Contains((string)created["url"]!, (await _host.SingleEmailToAsync("guest@example.com")).TextBody, StringComparison.Ordinal);

        await RunCleanupAsync(); // confirmed: stays
        Assert.Single(await RemoteEventsAsync());
        Assert.False((bool)(await LookupAsync((string)created["token"]!))["mayHaveChanged"]!);
    }

    [Fact]
    public async Task Remote_and_local_events_block_with_the_pages_buffers()
    {
        var page = await CreatePageAsync(new { bufferBeforeMinutes = 30, bufferAfterMinutes = 60, slotIntervalMinutes = 30 });
        await RemoteEventAsync("12:00", "13:00");

        Assert.Equal(
            ["08:00", "08:30", "09:00", "09:30", "10:00", "13:30", "14:00", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00"],
            await FreeAsync(page));
        await BookedAsync(page, "15:00");
        Assert.Equal(["08:00", "08:30", "09:00", "09:30", "10:00", "17:00"], await FreeAsync(page));

        await _olga.CreateEventAsync(EventApi.Timed(_calendar, start: $"{Iso(Day)}T08:00:00", end: $"{Iso(Day)}T09:00:00"));
        Assert.Equal(["09:30", "10:00", "17:00"], await FreeAsync(page));
        using var taken = await BookAsync(page, "08:00");
        await ProblemResponse.AssertProblemAsync(taken, HttpStatusCode.Conflict, ErrorCodes.Conflict);
    }

    [Fact]
    public async Task Moving_and_deleting_in_the_remote_calendar_counts()
    {
        var page = await CreatePageAsync(new { maxPerDay = 1 });
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;
        Assert.Empty(await FreeAsync(page));
        _clock.Advance(Duration.FromMinutes(5));

        var eventId = Assert.Single(await RemoteEventsAsync()).Id;
        var times = new { start = new { dateTime = $"{Iso(Day)}T14:00:00", timeZone = "Europe/Berlin" }, end = new { dateTime = $"{Iso(Day)}T15:00:00" } };
        using (var patched = await _remoteWeb.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", times, "*", "application/merge-patch+json"))
        {
            Assert.True(patched.StatusCode == HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(Ct));
        }

        var moved = await LookupAsync(token);
        Assert.Equal(At("14:00").ToDateTimeOffset(), (DateTimeOffset)moved["start"]!);
        Assert.False((bool)moved["mayHaveChanged"]!);
        Assert.Empty(await FreeAsync(page)); // still counts against the limit

        using (var deleted = await _remoteWeb.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{eventId}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal("cancelled", (string?)(await LookupAsync(token))["status"]);
        Assert.Contains("09:00", await FreeAsync(page));
    }

    [Fact]
    public async Task Two_guests_at_the_same_moment_get_one_appointment()
    {
        var page = await CreatePageAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => BookAsync(page, "09:00")));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Single(await RemoteEventsAsync());
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task While_the_remote_calendar_is_down_nothing_is_offered_or_booked()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;

        _server.Down = true;
        using var slots = await SlotsAsync(page);
        await ProblemResponse.AssertProblemAsync(slots, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        using var book = await BookAsync(page, "10:00");
        await ProblemResponse.AssertProblemAsync(book, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        var stored = await LookupAsync(token);
        Assert.Equal(("confirmed", true, true), ((string?)stored["status"], (bool)stored["canCancel"]!, (bool)stored["mayHaveChanged"]!));

        // Cancelling works at once; the event goes when the server is back.
        await CancelledAsync(token);
        await Assert.ThrowsAsync<RemoteCalendarUnreachableException>(RunCleanupAsync);
        _server.Down = false;
        Assert.Single(await RemoteEventsAsync());
        await RunCleanupAsync();
        Assert.Empty(await RemoteEventsAsync());
        Assert.Equal("guest", (string?)Assert.Single(await BookingsAsync(page))!["cancelledBy"]);
        Assert.Contains("09:00", await FreeAsync(page));
    }

    [Fact]
    public async Task An_event_whose_answer_was_lost_is_removed_again()
    {
        var page = await CreatePageAsync();
        _server.Before = request => request.Method == "PUT" ? throw new RemoteCalendarUnreachableException() : Task.CompletedTask;

        using var book = await BookAsync(page, "10:00");
        await ProblemResponse.AssertProblemAsync(book, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        _server.Before = null;
        Assert.Equal(0, await _host.QueryAsync(db => db.Bookings.CountAsync(Ct)));
        Assert.Contains("10:00", await FreeAsync(page));
        Assert.Empty(await _host.EmailsToAsync("guest@example.com"));

        // The request had arrived after all.
        var cleanup = (await CleanupsAsync())[^1];
        Assert.False(cleanup.OnlyIfUnconfirmed);
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRemoteCalendars>().CreateAsync(_link, new RemoteEvent($"{cleanup.BookingId}@booking", "Late", null, null, At("10:00"), At("11:00")), Ct);
        }

        Assert.Single(await RemoteEventsAsync());
        await RunCleanupAsync();
        Assert.Empty(await RemoteEventsAsync());
    }

    [Fact]
    public async Task The_host_cancels_without_a_mail_to_the_guest()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;
        var id = (Guid)Assert.Single(await BookingsAsync(page))!["id"]!;

        using var cancel = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/booking-pages/{page.Id}/bookings/{id}/cancel", new { });
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync(Ct));
        await RunCleanupAsync();

        Assert.Empty(await RemoteEventsAsync());
        Assert.Equal("cancelled", (string?)(await LookupAsync(token))["status"]);
        Assert.Single(await _host.EmailsToAsync("guest@example.com")); // the confirmation
    }

    [Fact]
    public async Task Age_removes_the_booking_here_and_leaves_the_event_there()
    {
        var page = await CreatePageAsync();
        await BookedAsync(page, "09:00");
        using var shown = await _guest.GetAsync($"/api/v1/public/booking-pages/{page.Slug}", Ct);
        Assert.True((bool)(await shown.JsonAsync())["privacy"]!["remoteOnly"]!);

        _clock.Advance(Duration.FromDays(7 + 91));
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BookingGuestData>().CleanUpAsync(Ct);
        }

        await RunCleanupAsync();
        Assert.Equal(0, await _host.QueryAsync(db => db.Bookings.CountAsync(Ct)));
        Assert.Single(await RemoteEventsAsync());
    }

    [Fact]
    public async Task Deleting_a_guests_data_deletes_the_event_there()
    {
        var page = await CreatePageAsync();
        await BookedAsync(page, "09:00");
        await BookedAsync(page, "11:00");
        var id = (Guid)(await BookingsAsync(page))[0]!["id"]!;

        using var deleted = await _olga.DeleteAsync($"/api/v1/booking-pages/{page.Id}/bookings/{id}?allOfGuest=true", Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await RunCleanupAsync();

        Assert.Single(await BookingsAsync(page)); // without an address here, the other one is not known to be the same guest's
        Assert.Single(await RemoteEventsAsync());
    }

    [Fact]
    public async Task A_disconnected_page_offers_nothing_and_never_stores_here()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;
        using var accounts = await _olga.GetAsync("/api/v1/caldav-connections", Ct);
        Assert.Equal(1, (int)(await accounts.JsonAsync())["items"]![0]!["links"]![0]!["bookingPageCount"]!);

        await _host.QueryAsync(db => db.CalDavConnections.ExecuteDeleteAsync(Ct));

        using var slots = await SlotsAsync(page);
        await ProblemResponse.AssertProblemAsync(slots, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        var lookup = await LookupAsync(token);
        Assert.Equal((false, true), ((bool)lookup["canCancel"]!, (bool)lookup["mayHaveChanged"]!));
        using var cancel = await CancelAsync(token);
        await ProblemResponse.AssertProblemAsync(cancel, HttpStatusCode.Conflict, ErrorCodes.Conflict);

        // Other settings can still be saved; the page stays remote-only.
        using var saved = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}", Settings(new { title = "New", remoteCalendarId = (Guid?)null }), "*");
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        Assert.True((bool)(await saved.JsonAsync())["remoteOnly"]!);

        // Stored here from now on, on purpose: the earlier appointment still takes its time.
        using var local = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}", Settings(new { remoteOnly = false, remoteCalendarId = (Guid?)null }), "*");
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        var free = await FreeAsync(page);
        Assert.DoesNotContain("09:00", free);
        Assert.Contains("10:00", free);
    }

    [Fact]
    public async Task Only_ones_own_live_links_can_be_chosen()
    {
        using var list = await _olga.GetAsync(new Uri("/api/v1/booking-pages/remote-calendars", UriKind.Relative), Ct);
        var item = Assert.Single((await list.JsonAsync())["items"]!.AsArray())!;
        Assert.Equal((_link, "Work", "Provider"), ((Guid)item["id"]!, (string?)item["name"], (string?)item["account"]));

        var email = ApiTestHost.UniqueEmail("eve");
        await _host.CreateUserAsync(email);
        using var eve = await _host.SignedInClientAsync(email);
        using var none = await eve.GetAsync(new Uri("/api/v1/booking-pages/remote-calendars", UriKind.Relative), Ct);
        Assert.Empty((await none.JsonAsync())["items"]!.AsArray());

        var calendar = await eve.CreateCalendarAsync();
        foreach (var link in new Guid?[] { _link, Guid.NewGuid(), null })
        {
            using var refused = await eve.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(new { calendarId = calendar, remoteCalendarId = link }));
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["remoteCalendarId"]);
        }
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    private Instant At(string time) => Day.At(LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(time).Value).InZoneStrictly(_berlin).ToInstant();

    private async Task<Guid> SeedLinkAsync(Guid userId, string username, string password, string url)
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new CalDavConnection
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Name = "Provider",
            ServerUrl = RemoteServer.Url.AbsoluteUri,
            Username = username,
            ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect(password),
        };
        var link = new CalDavLink { Id = Guid.CreateVersion7(), Url = url, Name = "Work", Mode = CalDavLinkMode.LiveOnly };
        connection.Links.Add(link);
        db.CalDavConnections.Add(connection);
        await db.SaveChangesAsync(Ct);
        return link.Id;
    }

    private JsonObject Settings(object overrides)
    {
        var settings = JsonSerializer.SerializeToNode(new
        {
            calendarId = _calendar,
            title = "First call",
            timeZone = "Europe/Berlin",
            durationMinutes = 60,
            weeklyHours = _weekdays.Select(day => new { day, start = "08:00", end = "18:00" }),
            remoteOnly = true,
            remoteCalendarId = _link,
            fields = new object[]
            {
                new { key = "mail", type = "email", label = "Email", required = true },
                new { key = "note", type = "textarea", label = "Note" },
            },
        })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(overrides)!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return settings;
    }

    private async Task<PageRef> CreatePageAsync(object? overrides = null)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(overrides ?? new { }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return new PageRef((Guid)body["id"]!, (string)body["slug"]!);
    }

    private Task<HttpResponseMessage> SlotsAsync(PageRef page) =>
        _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}/slots?from={Iso(Day)}&to={Iso(Day)}", UriKind.Relative), Ct);

    private async Task<string[]> FreeAsync(PageRef page)
    {
        using var response = await SlotsAsync(page);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return [.. (await response.JsonAsync())["items"]!.AsArray().Select(s => Instant.FromDateTimeOffset((DateTimeOffset)s!["start"]!).InZone(_berlin).ToString("HH:mm", null))];
    }

    private Task<HttpResponseMessage> BookAsync(PageRef page, string time) => _guest.SendJsonAsync(
        HttpMethod.Post,
        $"/api/v1/public/booking-pages/{page.Slug}/bookings",
        new { start = At(time).ToString(), name = "Mia Guest", answers = new { mail = "guest@example.com", note = "Very private" } });

    private async Task<JsonNode> BookedAsync(PageRef page, string time)
    {
        using var response = await BookAsync(page, time);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task<JsonArray> BookingsAsync(PageRef page)
    {
        using var response = await _olga.GetAsync(new Uri($"/api/v1/booking-pages/{page.Id}/bookings", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private async Task<JsonNode> LookupAsync(string token)
    {
        using var response = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/lookup", new { token });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private Task<HttpResponseMessage> CancelAsync(string token) => _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/cancel", new { token });

    private async Task CancelledAsync(string token)
    {
        using var response = await CancelAsync(token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("cancelled", (string?)(await response.JsonAsync())["status"]);
    }

    private async Task RemoteEventAsync(string start, string end) =>
        await _remoteWeb.CreateEventAsync(EventApi.Timed(_remoteCalendar, start: $"{Iso(Day)}T{start}:00", end: $"{Iso(Day)}T{end}:00"));

    private Task<List<Core.Events.Event>> RemoteEventsAsync() =>
        _remote.QueryAsync(db => db.Events.AsNoTracking().Where(e => e.DeletedAt == null).ToListAsync(Ct));

    private async Task<IReadOnlyList<RemoteBookingCleanup>> CleanupsAsync() =>
        [.. (await _host.QueryAsync(db => db.Set<Job>().AsNoTracking().Where(j => j.Type == RemoteBookingCleanupHandler.JobType).OrderBy(j => j.Id).Select(j => j.Payload).ToListAsync(Ct)))
            .Select(p => JsonSerializer.Deserialize<RemoteBookingCleanup>(p, JobContext.PayloadJson)!)];

    /// <summary>One attempt of every cleanup job, due or not.</summary>
    private async Task RunCleanupAsync()
    {
        foreach (var cleanup in await CleanupsAsync())
        {
            await using var scope = _host.Api.Services.CreateAsyncScope();
            var handler = ActivatorUtilities.CreateInstance<RemoteBookingCleanupHandler>(scope.ServiceProvider); // registered in the worker only
            await handler.HandleAsync(new JobContext(Guid.NewGuid(), RemoteBookingCleanupHandler.JobType, 1, 1, JsonSerializer.Serialize(cleanup, JobContext.PayloadJson)), Ct);
        }
    }

    private sealed record PageRef(Guid Id, string Slug);
}
