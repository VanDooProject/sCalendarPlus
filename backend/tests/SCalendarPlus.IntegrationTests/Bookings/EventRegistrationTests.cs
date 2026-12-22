using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Bookings;

/// <summary>
/// Registration for events (docs/architecture/booking.md §7) through the api: dates of single events and series,
/// maximum, waiting list, approval, and what changes of the event do to registrations.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class EventRegistrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _guest = null!;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LocalDate Day => _clock.GetCurrentInstant().InZone(_berlin).Date.PlusDays(7);

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.AddSingleton<IClock>(_clock));
        var email = ApiTestHost.UniqueEmail("olga");
        await _host.CreateUserAsync(email, displayName: "Olga");
        _olga = await _host.SignedInClientAsync(email);
        _calendar = await _olga.CreateCalendarAsync();
        _guest = _host.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _guest.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_full_date_fills_the_waiting_list_and_a_cancellation_moves_it_up()
    {
        var page = await CreatePageAsync(new { maxAttendees = 1, waitlist = true });
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);

        var first = await RegisteredAsync(page, ev.ToString(), "Ada");
        var second = await RegisteredAsync(page, ev.ToString(), "Ben");
        var third = await RegisteredAsync(page, ev.ToString(), "Cem");

        Assert.Equal(["confirmed", "waitlisted", "waitlisted"], new[] { first, second, third }.Select(r => (string?)r["booking"]!["status"]));
        var date = Assert.Single(await PublicDatesAsync(page))!;
        Assert.Equal((0, "waitlist"), ((int)date["seatsLeft"]!, (string?)date["state"]));

        await CancelAsync(first);
        Assert.Equal("confirmed", await StatusAsync(second));
        Assert.Equal("waitlisted", await StatusAsync(third));
        Assert.Contains(await _host.EmailsToAsync("ben@example.com"), m => m.Subject.StartsWith("Registration confirmed", StringComparison.Ordinal));

        await LinkAsync(page, ev, maxAttendees: 2); // more places
        Assert.Equal("confirmed", await StatusAsync(third));
        await _olga.GetEventAsync(ev); // cancelling a registration leaves the event alone
    }

    [Fact]
    public async Task Without_a_waiting_list_a_full_date_refuses_guests_also_at_the_same_time()
    {
        var page = await CreatePageAsync(new { maxAttendees = 2 });
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => RegisterAsync(page, ev.ToString(), $"Guest {i}")));

        Assert.Equal(2, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        foreach (var answer in answers)
        {
            answer.Dispose();
        }
    }

    [Fact]
    public async Task The_host_approves_or_declines_and_the_guest_sees_it_with_the_message()
    {
        var page = await CreatePageAsync(new { requiresApproval = true, maxAttendees = 1 });
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);
        var ada = await RegisteredAsync(page, ev.ToString(), "Ada");
        var ben = await RegisteredAsync(page, ev.ToString(), "Ben");
        Assert.Equal("pending", (string?)ada["booking"]!["status"]);
        var ids = (await BookingsAsync(page, ev.ToString())).ToDictionary(b => (string)b!["name"]!, b => (Guid)b!["id"]!);

        await DecideAsync(page, ids["Ada"], "approve", "Bring a laptop.", HttpStatusCode.OK);
        await DecideAsync(page, ids["Ben"], "approve", null, HttpStatusCode.Conflict); // full
        await DecideAsync(page, ids["Ben"], "decline", "Try the next one.", HttpStatusCode.OK);
        await DecideAsync(page, ids["Ada"], "decline", null, HttpStatusCode.Conflict); // confirmed: cancel instead

        var seen = await LookupAsync(ada);
        Assert.Equal(("confirmed", "Bring a laptop."), ((string?)seen["status"], (string?)seen["message"]));
        seen = await LookupAsync(ben);
        Assert.Equal(("declined", "Try the next one.", false), ((string?)seen["status"], (string?)seen["message"], (bool)seen["canCancel"]!));
        Assert.Contains(await _host.EmailsToAsync("ben@example.com"), m => m.TextBody.Contains("Try the next one.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_occurrence_of_a_series_is_a_date_and_registrations_follow_its_changes()
    {
        var page = await CreatePageAsync(new { maxDaysAhead = 40, maxAttendees = 1 });
        var series = await WorkshopAsync("FREQ=WEEKLY");
        await LinkAsync(page, series);
        var keys = (await PublicDatesAsync(page)).Select(d => (string)d!["key"]!).ToList();
        Assert.InRange(keys.Count, 4, 6);
        var second = await RegisteredAsync(page, keys[1], "Ada");
        var third = await RegisteredAsync(page, keys[2], "Ben");
        using (var full = await RegisterAsync(page, keys[1], "Cem"))
        {
            Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        }

        // The whole series an hour later.
        using (var moved = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{series}", new { start = Time(Day, "11:00"), end = Time(Day, "13:00") }, "*"))
        {
            Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(At(Day.PlusDays(7), "11:00"), Start(await LookupAsync(second)));

        // "This and following" from the third on: an hour later again, and still on the page.
        var recurrenceId = RecurrenceId(Day.PlusDays(14));
        using (var following = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{series}/split", new { recurrenceId, start = Time(Day.PlusDays(14), "12:00"), end = Time(Day.PlusDays(14), "14:00") }, "*"))
        {
            Assert.True(following.StatusCode == HttpStatusCode.Created, await following.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(("confirmed", At(Day.PlusDays(14), "12:00")), (await StatusAsync(third), Start(await LookupAsync(third))));
        Assert.Equal("confirmed", await StatusAsync(second));
        Assert.Equal(keys.Count, (await PublicDatesAsync(page)).Count);

        // Deleting one occurrence in the calendar cancels only its registrations.
        var one = Uri.EscapeDataString(RecurrenceId(Day.PlusDays(7)));
        using (var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{series}/occurrences/{one}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal("cancelled", await StatusAsync(second));
        Assert.Equal("confirmed", await StatusAsync(third));
    }

    [Fact]
    public async Task Registrations_follow_an_event_restored_to_an_older_version()
    {
        var page = await CreatePageAsync();
        var series = await WorkshopAsync("FREQ=WEEKLY");
        await LinkAsync(page, series);
        using (var moved = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{series}", new { start = Time(Day, "11:00"), end = Time(Day, "13:00") }, "*"))
        {
            Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Ct));
        }

        var second = await RegisteredAsync(page, (string)(await PublicDatesAsync(page))[1]!["key"]!, "Ada");
        Assert.Equal(At(Day.PlusDays(7), "11:00"), Start(await LookupAsync(second)));

        using (var restored = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/events/{series}/revisions/1/restore", ifMatch: "*"))
        {
            Assert.True(restored.StatusCode == HttpStatusCode.OK, await restored.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(("confirmed", At(Day.PlusDays(7), "10:00")), (await StatusAsync(second), Start(await LookupAsync(second))));
        Assert.Single(await PublicDatesAsync(page), d => Start(d!) == At(Day.PlusDays(7), "10:00"));
    }

    [Fact]
    public async Task Cancelling_a_date_tells_all_guests_and_deletes_the_event()
    {
        var page = await CreatePageAsync();
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);
        var ada = await RegisteredAsync(page, ev.ToString(), "Ada");

        using (var cancelled = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/booking-pages/{page.Id}/dates/cancel", new { date = ev, message = "The trainer is ill." }))
        {
            Assert.True(cancelled.StatusCode == HttpStatusCode.NoContent, await cancelled.Content.ReadAsStringAsync(Ct));
        }

        var seen = await LookupAsync(ada);
        Assert.Equal(("cancelled", "The trainer is ill."), ((string?)seen["status"], (string?)seen["message"]));
        Assert.Contains(await _host.EmailsToAsync("ada@example.com"), m => m.Subject.StartsWith("Cancelled", StringComparison.Ordinal));
        Assert.NotNull((await _host.StoredEventAsync(ev))!.DeletedAt);
        Assert.Empty(await PublicDatesAsync(page));
    }

    [Fact]
    public async Task Readers_of_the_event_see_numbers_and_names_only_when_the_page_says_so()
    {
        var group = await _olga.CreateGroupAsync();
        var email = ApiTestHost.UniqueEmail("vic");
        await _host.AddMemberAsync(group, await _host.CreateUserAsync(email, displayName: "Vic"), GroupRole.Viewer);
        using var viewer = await _host.SignedInClientAsync(email);
        _calendar = await _olga.CreateCalendarAsync("Club", group);
        var page = await CreatePageAsync();
        var ev = await WorkshopAsync();
        Assert.Null((await OfEventAsync(viewer, ev))["pageId"]);
        await LinkAsync(page, ev);
        await RegisteredAsync(page, ev.ToString(), "Ada");

        var seen = await OfEventAsync(viewer, ev);
        Assert.Equal((1, false), ((int)seen["date"]!["confirmed"]!, (bool)seen["canManage"]!));
        Assert.Null(seen["names"]);
        Assert.Equal("Ada", (string?)Assert.Single((await OfEventAsync(_olga, ev))["names"]!.AsArray()));

        await UpdatePageAsync(page, new { nameInEvent = true });
        Assert.Equal("Ada", (string?)Assert.Single((await OfEventAsync(viewer, ev))["names"]!.AsArray()));
    }

    [Fact]
    public async Task Only_events_with_times_of_the_pages_calendar_can_be_linked_and_only_to_one_page()
    {
        var page = await CreatePageAsync();
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);
        var other = await CreatePageAsync();
        using (var taken = await LinkRequestAsync(other, ev))
        {
            await ProblemResponse.AssertProblemAsync(taken, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        }

        var allDay = await _olga.CreateEventIdAsync(EventApi.AllDay(_calendar, start: Iso(Day), end: Iso(Day.PlusDays(1))));
        var elsewhere = await _olga.CreateEventIdAsync(EventApi.Timed(await _olga.CreateCalendarAsync("Other"), start: $"{Iso(Day)}T10:00:00", end: $"{Iso(Day)}T12:00:00"));
        foreach (var id in new[] { allDay, elsewhere })
        {
            using var refused = await LinkRequestAsync(other, id);
            await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        }

        // Unlinked: closed for new guests, the others keep their place.
        var ada = await RegisteredAsync(page, ev.ToString(), "Ada");
        using (var unlinked = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}/events/{ev}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, unlinked.StatusCode);
        }

        using var late = await RegisterAsync(page, ev.ToString(), "Ben");
        Assert.Equal(HttpStatusCode.NotFound, late.StatusCode);
        Assert.Equal("confirmed", await StatusAsync(ada));
    }

    [Fact]
    public async Task The_calendar_on_a_website_offers_registration_for_events_whose_details_it_shows()
    {
        var page = await CreatePageAsync(new { maxDaysAhead = 10, maxAttendees = 1 });
        var series = await WorkshopAsync("FREQ=WEEKLY;COUNT=2"); // the second one is beyond the ten days
        var restricted = await WorkshopAsync(title: "Internal");
        await WorkshopAsync(title: "Without registration");
        await LinkAsync(page, series);
        await LinkAsync(page, restricted);
        await _olga.SetOverridesAsync(restricted, new { principal = new { type = "anonymous" }, level = "free_busy" });

        var items = await WebsiteEventsAsync("read");
        Assert.Equal(4, items.Count);
        var offered = Assert.Single(items, e => e!["registration"] is not null)!;
        Assert.Equal(At(Day, "10:00"), Instant.FromDateTimeOffset((DateTimeOffset)offered["start"]!["utc"]!));
        var registration = offered["registration"]!;
        Assert.Equal((page.Slug, "open", 1, false), ((string)registration["slug"]!, (string)registration["state"]!, (int)registration["seatsLeft"]!, (bool)registration["requiresApproval"]!));

        await RegisteredAsync(page, (string)offered["id"]!, "Ada"); // the id is the date
        items = await WebsiteEventsAsync("read");
        Assert.Equal("full", (string?)Assert.Single(items, e => e!["registration"] is not null)!["registration"]!["state"]);
        Assert.DoesNotContain("Ada", items.ToJsonString(), StringComparison.Ordinal);
        Assert.All(await WebsiteEventsAsync("free_busy"), e => Assert.Null(e!["registration"]));

        await UpdatePageAsync(page, new { maxDaysAhead = 10, maxAttendees = 1, active = false });
        Assert.All(await WebsiteEventsAsync("read"), e => Assert.Null(e!["registration"]));

        await UpdatePageAsync(page, new { maxDaysAhead = 10, maxAttendees = 1 });
        Assert.Single(await WebsiteEventsAsync("read"), e => e!["registration"] is not null);
        await _host.QueryAsync(db => db.BookingPages.Where(p => p.Id == page.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.TakenDownAt, _clock.GetCurrentInstant()), Ct));
        Assert.All(await WebsiteEventsAsync("read"), e => Assert.Null(e!["registration"]));
    }

    [Fact]
    public async Task Registration_ends_with_the_notice_period()
    {
        var page = await CreatePageAsync(new { minNoticeMinutes = 8 * 24 * 60 });
        var ev = await WorkshopAsync();
        await LinkAsync(page, ev);

        Assert.Equal("closed", (string?)Assert.Single(await PublicDatesAsync(page))!["state"]);
        using var late = await RegisterAsync(page, ev.ToString(), "Ada");
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [Fact]
    public async Task Guests_are_deleted_by_age_counted_from_their_date_and_the_event_stays_as_it_is()
    {
        var page = await CreatePageAsync(new { guestDataDays = 10, maxDaysAhead = 60 });
        var series = await WorkshopAsync("FREQ=WEEKLY;COUNT=4", "Workshop with Ada");
        await LinkAsync(page, series);
        var keys = (await PublicDatesAsync(page)).Select(d => (string)d!["key"]!).ToList();
        await RegisteredAsync(page, keys[0], "Ada");
        await RegisteredAsync(page, keys[3], "Ben");

        _clock.Advance(Duration.FromDays(7 + 11));
        await using (var scope = _host.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BookingGuestData>().CleanUpAsync(Ct);
        }

        Assert.Equal(["Ben"], await _host.QueryAsync(db => db.Bookings.Select(b => b.Name).ToListAsync(Ct)));
        Assert.Equal("Workshop with Ada", (await _host.StoredEventAsync(series))!.Title);
    }

    /// <summary>What a new website link of the calendar shows visitors in the coming weeks.</summary>
    private async Task<JsonArray> WebsiteEventsAsync(string level)
    {
        using var link = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/calendars/{_calendar}/share-links", new { level, embed = true });
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/embed/calendar/events?from={Iso(Day.PlusDays(-7))}T00:00:00Z&to={Iso(Day.PlusDays(21))}T00:00:00Z");
        request.Headers.Add("X-Share-Token", (string)(await link.JsonAsync())["token"]!);
        using var response = await _guest.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    private static object Time(LocalDate day, string time) => new { dateTime = $"{Iso(day)}T{time}:00", timeZone = "Europe/Berlin" };

    private static Instant At(LocalDate day, string time) => day.At(LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(time).Value).InZoneStrictly(_berlin).ToInstant();

    private static string RecurrenceId(LocalDate day) => InstantPattern.ExtendedIso.Format(At(day, "11:00"));

    private static Instant Start(JsonNode booking) => Instant.FromDateTimeOffset((DateTimeOffset)booking["start"]!);

    private Task<Guid> WorkshopAsync(string? rrule = null, string title = "Workshop") => _olga.CreateEventIdAsync(new
    {
        calendarId = _calendar,
        title,
        start = Time(Day, "10:00"),
        end = Time(Day, "12:00"),
        recurrence = rrule is null ? null : new { rrule },
    });

    private JsonObject Settings(object? overrides)
    {
        var settings = System.Text.Json.JsonSerializer.SerializeToNode(new
        {
            calendarId = _calendar,
            kind = "event",
            title = "Pottery",
            timeZone = "Europe/Berlin",
            fields = new[] { new { key = "mail", type = "email", label = "Email", required = true } },
        })!.AsObject();
        foreach (var (key, value) in System.Text.Json.JsonSerializer.SerializeToNode(overrides ?? new { })!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return settings;
    }

    private async Task<PageRef> CreatePageAsync(object? overrides = null)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(overrides));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return new PageRef((Guid)body["id"]!, (string)body["slug"]!);
    }

    private async Task UpdatePageAsync(PageRef page, object overrides)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}", Settings(overrides), "*");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<HttpResponseMessage> LinkRequestAsync(PageRef page, Guid ev, int? maxAttendees = null) =>
        _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}/events/{ev}", new { maxAttendees });

    private async Task LinkAsync(PageRef page, Guid ev, int? maxAttendees = null)
    {
        using var response = await LinkRequestAsync(page, ev, maxAttendees);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<HttpResponseMessage> RegisterAsync(PageRef page, string date, string name) => _guest.SendJsonAsync(
        HttpMethod.Post,
        $"/api/v1/public/booking-pages/{page.Slug}/bookings",
        new { date, name, answers = new { mail = $"{name.ToLowerInvariant().Replace(' ', '.')}@example.com" } });

    private async Task<JsonNode> RegisteredAsync(PageRef page, string date, string name)
    {
        using var response = await RegisterAsync(page, date, name);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task DecideAsync(PageRef page, Guid booking, string decision, string? message, HttpStatusCode expected)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/booking-pages/{page.Id}/bookings/{booking}/{decision}", new { message });
        Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<JsonArray> PublicDatesAsync(PageRef page)
    {
        using var response = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}/dates", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private async Task<JsonArray> BookingsAsync(PageRef page, string date)
    {
        using var response = await _olga.GetAsync(new Uri($"/api/v1/booking-pages/{page.Id}/bookings?date={Uri.EscapeDataString(date)}", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.JsonAsync())["items"]!.AsArray();
    }

    private static async Task<JsonNode> OfEventAsync(HttpClient client, Guid ev)
    {
        using var response = await client.GetAsync(new Uri($"/api/v1/events/{ev}/registrations", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private Task<JsonNode> LookupAsync(JsonNode created) => ByTokenAsync("lookup", created);

    private async Task<string?> StatusAsync(JsonNode created) => (string?)(await LookupAsync(created))["status"];

    private Task<JsonNode> CancelAsync(JsonNode created) => ByTokenAsync("cancel", created);

    private async Task<JsonNode> ByTokenAsync(string action, JsonNode created)
    {
        using var response = await _guest.SendJsonAsync(HttpMethod.Post, $"/api/v1/public/bookings/{action}", new { token = (string)created["token"]! });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private sealed record PageRef(Guid Id, string Slug);
}
