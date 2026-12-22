using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Bookings;

/// <summary>
/// Appointment booking (docs/architecture/booking.md) through the api: free times with buffers, booking as an
/// anonymous guest, cancelling from both sides, and who sees what. Every test uses its own calendar of Olga;
/// <see cref="Day"/> is a week ahead, open 08:00–18:00 Berlin.
/// </summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BookingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeZone _berlin = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
    private static readonly string[] _weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _guest = null!;
    private Guid _olgaId;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LocalDate Day => _clock.GetCurrentInstant().InZone(_berlin).Date.PlusDays(7);

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, services: s => s.AddSingleton<IClock>(_clock));
        (_olgaId, _olga) = await PersonAsync(_host, "olga");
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
    public async Task Times_are_free_only_with_30_minutes_before_and_1_hour_after()
    {
        var page = await CreatePageAsync(new { bufferBeforeMinutes = 30, bufferAfterMinutes = 60, slotIntervalMinutes = 30 });
        await _olga.CreateEventAsync(Event("12:00", "13:00"));

        Assert.Equal(
            ["08:00", "08:30", "09:00", "09:30", "10:00", "13:30", "14:00", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00"],
            await FreeAsync(page));
        using var taken = await BookAsync(page, "10:30");
        await ProblemResponse.AssertProblemAsync(taken, HttpStatusCode.Conflict, ErrorCodes.Conflict);

        await BookedAsync(page, "15:00");
        Assert.Equal(["08:00", "08:30", "09:00", "09:30", "10:00", "17:00"], await FreeAsync(page));
    }

    [Fact]
    public async Task Free_and_cancelled_events_do_not_block_and_all_day_events_only_when_set()
    {
        var page = await CreatePageAsync();
        await _olga.CreateEventAsync(EventApi.Timed(_calendar, start: $"{Iso(Day)}T09:00:00", end: $"{Iso(Day)}T10:00:00", transparency: "transparent"));
        Assert.Equal(10, (await FreeAsync(page)).Length);

        await _olga.CreateEventAsync(EventApi.AllDay(_calendar, start: Iso(Day), end: Iso(Day.PlusDays(1))));
        Assert.Empty(await FreeAsync(page));

        await UpdatePageAsync(page, new { allDayEventsBlock = false });
        Assert.Equal(10, (await FreeAsync(page)).Length);
    }

    [Fact]
    public async Task Recurring_events_block_every_occurrence()
    {
        var page = await CreatePageAsync();
        await _olga.CreateEventAsync(new
        {
            calendarId = _calendar,
            title = "Standup",
            start = new { dateTime = $"{Iso(Day.PlusDays(-3))}T08:00:00", timeZone = "Europe/Berlin" },
            end = new { dateTime = $"{Iso(Day.PlusDays(-3))}T17:00:00" },
            recurrence = new { rrule = "FREQ=DAILY" },
        });

        Assert.Equal(["17:00"], await FreeAsync(page));
    }

    [Fact]
    public async Task Booking_creates_the_event_and_works_through_the_link()
    {
        var page = await CreatePageAsync(new { location = "Room 1", defaultCountry = "AT", nameInEvent = true, fields = Fields() });

        var created = await BookedAsync(page, "09:00", Answers());

        Assert.Equal("confirmed", (string?)created["booking"]!["status"]);
        Assert.True((bool)created["emailSent"]!);
        var token = (string)created["token"]!;
        Assert.Equal("https://app.example.test/appointment?token=" + token, (string?)created["url"]);
        Assert.Contains((string)created["url"]!, (await _host.SingleEmailToAsync("guest@example.com")).TextBody, StringComparison.Ordinal);

        var booking = Assert.Single(await BookingsAsync(page))!;
        Assert.Equal("+4315136100", Answer(booking, "phone"));
        Assert.Equal("AT", (string?)booking["answers"]!.AsArray().Single(a => (string?)a!["key"] == "invoice")!["address"]!["country"]);
        var (ev, _) = await _olga.GetEventAsync((Guid)booking["eventId"]!);
        Assert.Equal("First call: Mia Guest", (string?)ev["title"]);
        Assert.Equal("Room 1", (string?)ev["location"]);
        Assert.Null((string?)ev["description"]); // answers stay with the managers unless detailsInEvent

        using var lookup = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/lookup", new { token });
        Assert.True((bool)(await lookup.JsonAsync())["canCancel"]!);

        for (var i = 0; i < 2; i++) // cancelling again changes nothing
        {
            using var cancel = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/cancel", new { token });
            Assert.Equal("cancelled", (string?)(await cancel.JsonAsync())["status"]);
        }

        Assert.Equal(2, (await _host.EmailsToAsync("guest@example.com")).Count);
        Assert.Contains("09:00", await FreeAsync(page));
        Assert.Equal("guest", (string?)Assert.Single(await BookingsAsync(page))!["cancelledBy"]);
        Assert.NotNull((await _host.StoredEventAsync((Guid)booking["eventId"]!))!.DeletedAt);
    }

    [Fact]
    public async Task Answers_can_be_copied_to_the_event()
    {
        var page = await CreatePageAsync(new { detailsInEvent = true, defaultCountry = "AT", fields = Fields() });

        await BookedAsync(page, "09:00", Answers());

        var (ev, _) = await _olga.GetEventAsync((Guid)Assert.Single(await BookingsAsync(page))!["eventId"]!);
        Assert.Contains("Phone: +4315136100", (string?)ev["description"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_answers_name_the_field()
    {
        var page = await CreatePageAsync(new { fields = Fields() });

        using var response = await BookAsync(page, "09:00", new { mail = "nope", phone = "123", invoice = new { street = "Ring 1", postalCode = "1", city = "Wien", country = "AT", name = "Mia" } }, name: new string('x', 500));

        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.Equal(["answers.invoice.postalCode", "answers.mail", "answers.phone", "name"], problem["errors"]!.AsObject().Select(e => e.Key).Order(StringComparer.Ordinal));
        Assert.Empty(await BookingsAsync(page));
    }

    [Fact]
    public async Task Forms_have_flows_and_hidden_fields()
    {
        object kind = new { key = "kind", type = "select", label = "Kind", required = true, options = new[] { new { key = "private", label = "Private" }, new { key = "company", label = "Company" } } };
        object invoice = new { key = "vat", type = "text", label = "VAT id", required = true, showIf = new { field = "kind", options = new[] { "company" } } };
        var page = await CreatePageAsync(new { fields = new[] { kind, invoice, new { key = "secret", type = "text", label = "Internal", required = true, hidden = true } } });

        var shown = (await PublicPageAsync(page))["fields"]!.AsArray();
        Assert.Equal(["kind", "vat"], shown.Select(f => (string?)f!["key"]));
        Assert.Equal("kind", (string?)shown[1]!["showIf"]!["field"]);

        using var refused = await BookAsync(page, "09:00", new { kind = "company" });
        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.Equal(["answers.vat"], problem["errors"]!.AsObject().Select(e => e.Key));
        await BookedAsync(page, "09:00", new { kind = "private" });

        await RefusedAsync(new { fields = new[] { invoice, kind } }, "fields[0].showIf");
        foreach (var options in new string[][] { ["other"], [] })
        {
            await RefusedAsync(new { fields = new[] { kind, new { key = "vat", type = "text", label = "VAT id", showIf = new { field = "kind", options } } } }, "fields[1].showIf");
        }
    }

    [Fact]
    public async Task Guests_get_the_texts_of_their_language_and_the_host_the_pages_own()
    {
        object[] fields =
        [
            new { key = "mail", type = "email", label = "Email", required = true, translations = new { de = new { label = "E-Mail" } } },
            new { key = "kind", type = "select", label = "Kind", options = new[] { new { key = "company", label = "Company", translations = new { de = "Firma" } } } },
        ];
        var page = await CreatePageAsync(new { location = "Office", translations = new { de = new { title = "Erstgespräch", location = " " } }, fields });

        var shown = await PublicPageAsync(page);
        Assert.Equal("en", (string?)shown["language"]);
        Assert.Equal("Erstgespräch", (string?)shown["translations"]!["de"]!["title"]);
        Assert.Equal("E-Mail", (string?)shown["fields"]![0]!["translations"]!["de"]!["label"]);
        Assert.Equal("Firma", (string?)shown["fields"]![1]!["options"]![0]!["translations"]!["de"]);

        var email = ApiTestHost.UniqueEmail("gast");
        using var response = await _guest.SendJsonAsync(HttpMethod.Post, $"/api/v1/public/booking-pages/{page.Slug}/bookings", new { start = At("09:00").ToString(), name = "Gina", locale = "de", answers = new { mail = email, kind = "company" } });
        var created = await response.JsonAsync();
        Assert.Equal("Erstgespräch", (string?)created["booking"]!["title"]);
        Assert.Equal("Office", (string?)created["booking"]!["location"]);
        Assert.Equal("Termin bestätigt: Erstgespräch", Assert.Single(await _host.EmailsToAsync(email)).Subject);
        var booking = Assert.Single(await BookingsAsync(page))!;
        Assert.Equal("Company", Answer(booking, "kind"));

        await RefusedAsync(new { language = "fr" }, "language");
        await RefusedAsync(new { translations = new { en = new { title = "x" } } }, "translations.en");
        await RefusedAsync(new { fields = new[] { new { key = "a", type = "text", label = "A", translations = new { fr = new { label = "x" } } } } }, "fields[0].translations.fr");
    }

    [Fact]
    public async Task Two_guests_at_the_same_moment_get_one_appointment()
    {
        var page = await CreatePageAsync();
        var second = await CreatePageAsync(); // another page of the same calendar competes for the same time

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => BookAsync(i % 2 == 0 ? page : second, "09:00")));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.All(responses, r => r.Dispose());
    }

    [Fact]
    public async Task Additional_calendars_block_as_long_as_their_adder_sees_them()
    {
        var (annaId, anna) = await PersonAsync(_host, "anna");
        using var _ = anna;
        var annas = await anna.CreateCalendarAsync("Anna");
        using (var refused = await CreateAsync(new { busyCalendarIds = new[] { annas } }))
        {
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["busyCalendarIds"]);
        }

        await _host.GrantAsync(annas, _olgaId, CalendarLevel.FreeBusy);
        var page = await CreatePageAsync(new { busyCalendarIds = new[] { annas } });
        await anna.CreateEventAsync(EventApi.Timed(annas, start: $"{Iso(Day)}T08:00:00", end: $"{Iso(Day)}T17:00:00"));
        Assert.Equal(["17:00"], await FreeAsync(page));

        await _host.QueryAsync(db => db.CalendarGrants.Where(g => g.CalendarId == annas).ExecuteDeleteAsync(Ct));
        Assert.Equal(10, (await FreeAsync(page)).Length);
        Assert.NotEqual(annaId, _olgaId);
    }

    [Fact]
    public async Task Moving_or_deleting_the_event_updates_the_appointment()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;
        var eventId = (Guid)Assert.Single(await BookingsAsync(page))!["eventId"]!;

        using (var moved = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{eventId}", new { start = new { dateTime = $"{Iso(Day)}T11:00:00", timeZone = "Europe/Berlin" }, end = new { dateTime = $"{Iso(Day)}T12:00:00" } }, "*", "application/merge-patch+json"))
        {
            Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(At("11:00"), Start(await LookupAsync(token)));
        var free = await FreeAsync(page);
        Assert.Contains("09:00", free);
        Assert.DoesNotContain("11:00", free);

        using (var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/events/{eventId}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal("cancelled", (string?)(await LookupAsync(token))["status"]);
    }

    [Fact]
    public async Task The_host_cancels_and_past_appointments_stay()
    {
        var page = await CreatePageAsync();
        await BookedAsync(page, "09:00");
        var token = (string)(await BookedAsync(page, "10:00"))["token"]!;
        var rows = await BookingsAsync(page); // newest first
        Assert.Equal([At("10:00"), At("09:00")], rows.Select(b => Start(b!)));

        using (var cancelled = await _olga.SendJsonAsync(HttpMethod.Post, $"/api/v1/booking-pages/{page.Id}/bookings/{rows[1]!["id"]}/cancel"))
        {
            Assert.Equal("host", (string?)(await cancelled.JsonAsync())["cancelledBy"]);
        }

        _clock.Advance(At("10:00") - _clock.GetCurrentInstant());
        using var late = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/cancel", new { token });
        await ProblemResponse.AssertProblemAsync(late, HttpStatusCode.Conflict, ErrorCodes.Conflict);
        Assert.False((bool)(await LookupAsync(token))["canCancel"]!);
    }

    [Fact]
    public async Task Pages_of_suspended_accounts_are_not_found_until_the_suspension_is_lifted()
    {
        var page = await CreatePageAsync();
        await _host.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE users SET suspended_at = now() WHERE id = {_olgaId}", Ct));

        using var hidden = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(hidden, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        using var refused = await BookAsync(page, "10:00");
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.NotFound, ErrorCodes.NotFound);

        await _host.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE users SET suspended_at = NULL WHERE id = {_olgaId}", Ct));
        await BookedAsync(page, "10:00");
    }

    [Fact]
    public async Task Inactive_pages_and_pages_of_frozen_calendars_are_not_found()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;

        await UpdatePageAsync(page, new { active = false });
        await AssertNotFoundAsync(page);
        Assert.Equal("confirmed", (string?)(await LookupAsync(token))["status"]); // the guest's link keeps working

        await UpdatePageAsync(page, new { active = true });
        await _host.QueryAsync(db => db.Calendars.Where(c => c.Id == _calendar).ExecuteUpdateAsync(c => c.SetProperty(x => x.FrozenAt, _clock.GetCurrentInstant()), Ct));
        await AssertNotFoundAsync(page);
    }

    [Fact]
    public async Task Settings_are_checked_and_addresses_unique()
    {
        var page = await CreatePageAsync(new { slug = "first-call" });
        Assert.Equal("first-call", page.Slug);

        await RefusedAsync(new { slug = "first-call" }, "slug");
        await RefusedAsync(new { slug = "Ü" }, "slug");
        await RefusedAsync(new { durationMinutes = 0 }, "durationMinutes");
        await RefusedAsync(new { bufferAfterMinutes = -1 }, "bufferAfterMinutes");
        await RefusedAsync(new { weeklyHours = new[] { new { day = "monday", start = "17:00", end = "09:00" } } }, null);
        await RefusedAsync(new { fields = new[] { new { key = "a", type = "select", label = "A" } } }, null);
        await RefusedAsync(new { fields = new[] { new { key = "a", type = "text", label = "A" }, new { key = "a", type = "text", label = "B" } } }, null);
        await RefusedAsync(new { fields = new[] { new { key = "a", type = "file", label = "A" } } }, "fields[0].type");

        using var zone = await CreateAsync(new { timeZone = "Mars/Base" });
        await ProblemResponse.AssertProblemAsync(zone, HttpStatusCode.UnprocessableEntity, ErrorCodes.TimeZoneInvalid);
    }

    [Fact]
    public async Task Updates_need_the_current_etag_and_deleting_keeps_the_events()
    {
        var page = await CreatePageAsync();
        var token = (string)(await BookedAsync(page, "09:00"))["token"]!;
        var eventId = (Guid)Assert.Single(await BookingsAsync(page))!["eventId"]!;
        using var current = await _olga.GetAsync(new Uri($"/api/v1/booking-pages/{page.Id}", UriKind.Relative), Ct);
        var etag = current.Headers.ETag!.ToString();

        await UpdatePageAsync(page, new { title = "Second call" }, etag);
        using (var stale = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}", Settings(new { }), etag))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}", ifMatch: "*"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using var lookup = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/lookup", new { token });
        await ProblemResponse.AssertProblemAsync(lookup, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid);
        await _olga.GetEventAsync(eventId);
        Assert.Equal(0, await _host.QueryAsync(db => db.Bookings.CountAsync(Ct)));
    }

    [Fact]
    public async Task Members_below_manage_see_the_event_but_neither_page_nor_answers()
    {
        var (viewerId, viewer) = await PersonAsync(_host, "vic");
        using var _ = viewer;
        var group = await _olga.CreateGroupAsync();
        await _host.AddMemberAsync(group, viewerId, GroupRole.Viewer);
        _calendar = await _olga.CreateCalendarAsync("Club", group);
        var page = await CreatePageAsync(new { defaultCountry = "AT", fields = Fields() });
        await BookedAsync(page, "09:00", Answers());

        using var pages = await viewer.GetAsync(new Uri("/api/v1/booking-pages", UriKind.Relative), Ct);
        Assert.Empty((await pages.JsonAsync())["items"]!.AsArray());
        using var bookings = await viewer.GetAsync(new Uri($"/api/v1/booking-pages/{page.Id}/bookings", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(bookings, HttpStatusCode.Forbidden, ErrorCodes.InsufficientPermission);
        var (ev, _) = await viewer.GetEventAsync((Guid)Assert.Single(await BookingsAsync(page))!["eventId"]!);
        Assert.DoesNotContain("4315136100", ev.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_mail_booking_and_cancelling_work_and_nothing_is_queued()
    {
        await using var host = await ApiTestHost.StartAsync(postgres, s => s["Email:Enabled"] = "false", s => s.AddSingleton<IClock>(_clock));
        (_, var olga) = await PersonAsync(host, "olga");
        (var before, _olga) = (_olga, olga);
        before.Dispose();
        _calendar = await _olga.CreateCalendarAsync();
        _guest.Dispose();
        _guest = host.CreateClient();
        var page = await CreatePageAsync(new { defaultCountry = "AT", fields = Fields() });

        var created = await BookedAsync(page, "09:00", Answers());

        Assert.False((bool)created["emailSent"]!);
        using var cancel = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/cancel", new { token = (string)created["token"]! });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Empty(await host.EmailsToAsync("guest@example.com"));
    }

    private static object[] Fields() =>
    [
        new { key = "mail", type = "email", label = "Email", required = true },
        new { key = "phone", type = "phone", label = "Phone", required = true },
        new { key = "invoice", type = "billing_address", label = "Billing address", required = true },
        new { key = "note", type = "textarea", label = "Note" },
    ];

    private static object Answers() => new
    {
        mail = "guest@example.com",
        phone = "01 5136100",
        invoice = new { name = "Mia Guest", street = "Ring 1", postalCode = "1010", city = "Wien", country = "AT" },
    };

    private static async Task<(Guid Id, HttpClient Client)> PersonAsync(ApiTestHost host, string name)
    {
        var email = ApiTestHost.UniqueEmail(name);
        return (await host.CreateUserAsync(email, displayName: name), await host.SignedInClientAsync(email));
    }

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    private static Instant Start(JsonNode booking) => Instant.FromDateTimeOffset((DateTimeOffset)booking["start"]!);

    private static string? Answer(JsonNode booking, string key) => (string?)booking["answers"]!.AsArray().Single(a => (string?)a!["key"] == key)!["text"];

    private Instant At(string time) => Day.At(LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(time).Value).InZoneStrictly(_berlin).ToInstant();

    private object Event(string start, string end) => EventApi.Timed(_calendar, start: $"{Iso(Day)}T{start}:00", end: $"{Iso(Day)}T{end}:00");

    /// <summary>The default settings with <paramref name="overrides"/> on top.</summary>
    private JsonObject Settings(object overrides)
    {
        var settings = System.Text.Json.JsonSerializer.SerializeToNode(new
        {
            calendarId = _calendar,
            title = "First call",
            timeZone = "Europe/Berlin",
            durationMinutes = 60,
            weeklyHours = _weekdays.Select(day => new { day, start = "08:00", end = "18:00" }),
        })!.AsObject();
        foreach (var (key, value) in System.Text.Json.JsonSerializer.SerializeToNode(overrides)!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return settings;
    }

    private Task<HttpResponseMessage> CreateAsync(object overrides) => _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(overrides));

    private async Task<PageRef> CreatePageAsync(object? overrides = null)
    {
        using var response = await CreateAsync(overrides ?? new { });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return new PageRef((Guid)body["id"]!, (string)body["slug"]!);
    }

    private async Task UpdatePageAsync(PageRef page, object overrides, string ifMatch = "*")
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}", Settings(overrides), ifMatch);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task RefusedAsync(object overrides, string? field)
    {
        using var response = await CreateAsync(overrides);
        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        if (field is not null)
        {
            Assert.NotNull(problem["errors"]![field]);
        }
    }

    private async Task<string[]> FreeAsync(PageRef page)
    {
        using var response = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}/slots?from={Iso(Day)}&to={Iso(Day)}", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return [.. (await response.JsonAsync())["items"]!.AsArray().Select(s => Start(s!).InZone(_berlin).ToString("HH:mm", null))];
    }

    private Task<HttpResponseMessage> BookAsync(PageRef page, string time, object? answers = null, string name = "Mia Guest") =>
        _guest.SendJsonAsync(HttpMethod.Post, $"/api/v1/public/booking-pages/{page.Slug}/bookings", new { start = At(time).ToString(), name, answers });

    private async Task<JsonNode> BookedAsync(PageRef page, string time, object? answers = null)
    {
        using var response = await BookAsync(page, time, answers);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task<JsonNode> PublicPageAsync(PageRef page)
    {
        using var response = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}", UriKind.Relative), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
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

    private async Task AssertNotFoundAsync(PageRef page)
    {
        using var get = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}", UriKind.Relative), Ct);
        await ProblemResponse.AssertProblemAsync(get, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        using var book = await BookAsync(page, "10:00");
        await ProblemResponse.AssertProblemAsync(book, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    private sealed record PageRef(Guid Id, string Slug);
}
