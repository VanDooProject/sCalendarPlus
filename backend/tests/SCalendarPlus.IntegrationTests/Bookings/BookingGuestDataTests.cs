using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Erasures;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Infrastructure.Erasures;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Bookings;

/// <summary>How long guests' data lives (docs/architecture/booking.md §5): by age, for current customers, on request.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BookingGuestDataTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly string[] _weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
    private readonly MutableClock _clock = new();
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private HttpClient _guest = null!;
    private Guid _calendar;
    private string _email = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, s => s["Booking:MaxPerIpPerDay"] = "3", s =>
        {
            s.AddSingleton<IClock>(_clock);
            s.AddSingleton<IStartupFilter, FixedAddress>();
        });
        _email = ApiTestHost.UniqueEmail("olga");
        await _host.CreateUserAsync(_email);
        _olga = await _host.SignedInClientAsync(_email);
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
    public async Task The_name_is_not_in_the_event_unless_the_page_says_so()
    {
        await BookAsync(await PageAsync());
        Assert.Equal("First call", (await EventAsync()).Title);
    }

    [Fact]
    public async Task Data_is_deleted_90_days_after_the_appointment_and_leaves_the_event()
    {
        var page = await PageAsync(new { nameInEvent = true, detailsInEvent = true });
        var token = await BookAsync(page);
        Assert.Equal("First call: Mia Guest", (await EventAsync()).Title);

        _clock.Advance(Duration.FromDays(90)); // the appointment is a week ahead
        await CleanUpAsync();
        Assert.Single(await BookingsAsync());

        _clock.Advance(Duration.FromDays(10));
        await CleanUpAsync();
        Assert.Empty(await BookingsAsync());
        var ev = await EventAsync();
        Assert.Equal(("First call", null, false), (ev.Title, ev.Description, ev.IsDeleted));
        using var lookup = await _guest.SendJsonAsync(HttpMethod.Post, "/api/v1/public/bookings/lookup", new { token });
        await ProblemResponse.AssertProblemAsync(lookup, HttpStatusCode.BadRequest, ErrorCodes.TokenInvalid);
    }

    [Fact]
    public async Task Older_versions_of_the_event_go_too_even_when_the_event_no_longer_names_the_guest()
    {
        var page = await PageAsync(new { nameInEvent = true, detailsInEvent = true });
        await BookAsync(page);
        var id = (await EventAsync()).Id;
        using (var renamed = await _olga.SendJsonAsync(HttpMethod.Patch, $"/api/v1/events/{id}", new { title = "Call", description = (string?)null }, "*"))
        {
            Assert.True(renamed.StatusCode == HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync(Ct));
        }

        Assert.Contains(await RevisionsAsync(id), r => r.Snapshot.Contains("Mia Guest", StringComparison.Ordinal));
        using var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}/bookings/{(await BookingsAsync())[0].Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Empty(await RevisionsAsync(id));
        Assert.Equal("Call", (await EventAsync()).Title);
        var history = await _olga.GetStringAsync(new Uri($"/api/v1/audit?resourceType=event&resourceId={id}", UriKind.Relative), Ct);
        Assert.Contains("event.updated", history, StringComparison.Ordinal);
        Assert.DoesNotContain("Mia Guest", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deletions_on_request_are_recorded_and_repeated_after_a_restore()
    {
        var page = await PageAsync(new { nameInEvent = true });
        await BookAsync(page);
        var first = (await BookingsAsync()).Single();
        using (var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}/bookings/{first.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var other = await PageAsync();
        await BookAsync(other, day: 8);
        var second = (await BookingsAsync()).Single();
        using (var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{other.Id}", ifMatch: "*"))
        {
            Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync(Ct));
        }

        Assert.Equal(new[] { first.Id, second.Id }.Order(), (await _host.QueryAsync(db => db.Set<Erasure>().Where(e => e.Kind == ErasureKinds.Booking).Select(e => e.SubjectId).ToListAsync(Ct))).Order());

        // The backup brings the first booking and the guest's name in its event back.
        await _host.QueryAsync(async db =>
        {
            db.Add(first);
            return await db.SaveChangesAsync(Ct);
        });
        await _host.ExecuteSqlAsync($"UPDATE events SET title = 'First call: Mia Guest' WHERE id = {first.EventId}");
        var result = await _host.Api.Services.GetRequiredService<ErasureReplay>().RunAsync(Ct);

        Assert.Equal((1, 1), (result.Bookings, result.Total));
        Assert.Empty(await BookingsAsync());
        Assert.Equal("First call", await _host.QueryAsync(db => db.Events.Where(e => e.Id == first.EventId).Select(e => e.Title).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Each_page_has_its_own_period()
    {
        await BookAsync(await PageAsync(new { guestDataDays = 5 }), day: 3);
        await BookAsync(await PageAsync(), day: 4);

        _clock.Advance(Duration.FromDays(12));
        await CleanUpAsync();

        Assert.Equal(90, await _host.QueryAsync(db => db.Bookings.Join(db.BookingPages, b => b.PageId, p => p.Id, (_, p) => p.GuestDataDays).SingleAsync(Ct)));
        foreach (var days in new[] { 0, 1096 })
        {
            using var refused = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(new { guestDataDays = days }));
            var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
            Assert.NotNull(problem["errors"]!["guestDataDays"]);
        }
    }

    [Fact]
    public async Task A_moved_appointment_counts_from_its_new_time()
    {
        await BookAsync(await PageAsync());
        var later = _clock.GetCurrentInstant() + Duration.FromDays(60);
        await _host.QueryAsync(db => db.Events.ExecuteUpdateAsync(s => s.SetProperty(e => e.StartUtc, later).SetProperty(e => e.EndUtc, later + Duration.FromHours(1)), Ct));

        _clock.Advance(Duration.FromDays(100));
        await CleanUpAsync();
        Assert.Single(await BookingsAsync());

        _clock.Advance(Duration.FromDays(51));
        await CleanUpAsync();
        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task Current_customers_stay_until_90_days_after_the_mark_is_removed()
    {
        var page = await PageAsync();
        await BookAsync(page, email: "Guest@example.com");
        await BookAsync(await PageAsync(), day: 5, email: "guest@example.com");
        await BookAsync(page, day: 6, email: "other@example.com");
        var id = (await BookingsAsync()).Single(b => b.Email == "Guest@example.com").Id;

        await CustomerAsync(page, id, true);
        _clock.Advance(Duration.FromDays(300));
        await CleanUpAsync();
        Assert.Equal(2, (await BookingsAsync()).Count); // both of the same guest
        await BookAsync(page, email: "GUEST@example.com");
        Assert.All(await BookingsAsync(), b => Assert.True(b.Customer));

        _olga.Dispose(); // the session has expired
        _olga = await _host.SignedInClientAsync(_email);
        await CustomerAsync(page, id, false);
        _clock.Advance(Duration.FromDays(89));
        await CleanUpAsync();
        Assert.Equal(3, (await BookingsAsync()).Count);
        _clock.Advance(Duration.FromDays(12));
        await CleanUpAsync();
        Assert.Empty(await BookingsAsync());
    }

    [Fact]
    public async Task The_host_deletes_one_booking_or_everything_of_a_guest_at_any_time()
    {
        var page = await PageAsync(new { nameInEvent = true });
        await BookAsync(page, day: 4);
        await BookAsync(page, day: 5);
        await BookAsync(page, day: 6);
        var first = (await BookingsAsync())[0].Id;
        await CustomerAsync(page, first, true);

        using (var one = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}/bookings/{first}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, one.StatusCode);
        }

        var left = await BookingsAsync();
        Assert.Equal(2, left.Count);
        using (var all = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}/bookings/{left[0].Id}?allOfGuest=true"))
        {
            Assert.Equal(HttpStatusCode.NoContent, all.StatusCode);
        }

        Assert.Empty(await BookingsAsync());
        Assert.All(await _host.QueryAsync(db => db.Events.AsNoTracking().ToListAsync(Ct)), e => Assert.Equal(("First call", false), (e.Title, e.IsDeleted)));
        var audit = Assert.Single(await _host.AuditEventsAsync("booking", first), a => a.Action == BookingAuditActions.GuestDataDeleted);
        Assert.Equal((null, null), (audit.Before, audit.After));
    }

    [Fact]
    public async Task Deleting_a_page_takes_the_guests_out_of_its_events()
    {
        var page = await PageAsync(new { nameInEvent = true, detailsInEvent = true });
        await BookAsync(page);
        using var deleted = await _olga.SendJsonAsync(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}", ifMatch: "*");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var ev = await EventAsync();
        Assert.Equal(("First call", null), (ev.Title, ev.Description));
    }

    [Fact]
    public async Task The_address_limits_bookings_and_is_deleted_after_90_days()
    {
        var page = await PageAsync(new { guestDataDays = 1000 });
        await BookAsync(page, day: 4);
        await BookAsync(page, day: 5);
        await BookAsync(page, day: 6);
        Assert.All(await BookingsAsync(), b => Assert.Equal("203.0.113.7", b.ClientIp));
        using (var tooMany = await SendAsync(page, 7, "guest@example.com"))
        {
            await ProblemResponse.AssertProblemAsync(tooMany, HttpStatusCode.TooManyRequests, ErrorCodes.RateLimited);
        }

        _clock.Advance(Duration.FromDays(89));
        await CleanUpAsync();
        Assert.All(await BookingsAsync(), b => Assert.NotNull(b.ClientIp));
        _clock.Advance(Duration.FromDays(2));
        await CleanUpAsync();
        Assert.Equal(3, (await BookingsAsync()).Count);
        Assert.All(await BookingsAsync(), b => Assert.Null(b.ClientIp));
        await BookAsync(page);
    }

    [Fact]
    public async Task Guests_get_what_the_privacy_notice_needs()
    {
        var page = await PageAsync(new { controller = "FC Lions, office@example.com", privacyUrl = "https://example.com/privacy", guestDataDays = 30, detailsInEvent = true });
        using var response = await _guest.GetAsync(new Uri($"/api/v1/public/booking-pages/{page.Slug}", UriKind.Relative), Ct);
        var privacy = (await response.JsonAsync())["privacy"]!;
        Assert.Equal(("FC Lions, office@example.com", "https://example.com/privacy"), ((string?)privacy["controller"], (string?)privacy["policyUrl"]));
        Assert.Equal((30, 90, false, true), ((int)privacy["guestDataDays"]!, (int)privacy["ipDays"]!, (bool)privacy["nameInEvent"]!, (bool)privacy["detailsInEvent"]!));

        using var refused = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(new { privacyUrl = "javascript:alert(1)" }));
        await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
    }

    private JsonObject Settings(object? overrides)
    {
        var settings = JsonSerializer.SerializeToNode(new
        {
            calendarId = _calendar,
            title = "First call",
            timeZone = "Europe/Berlin",
            durationMinutes = 60,
            weeklyHours = _weekdays.Select(day => new { day, start = "08:00", end = "18:00" }),
            fields = new object[] { new { key = "mail", type = "email", label = "Email" }, new { key = "note", type = "textarea", label = "Note" } },
        })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(overrides ?? new { })!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return settings;
    }

    private async Task<PageRef> PageAsync(object? overrides = null)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", Settings(overrides));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return new PageRef((Guid)body["id"]!, (string)body["slug"]!);
    }

    private Task<HttpResponseMessage> SendAsync(PageRef page, int day, string email)
    {
        var zone = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
        var start = _clock.GetCurrentInstant().InZone(zone).Date.PlusDays(day).At(new LocalTime(9, 0)).InZoneStrictly(zone).ToInstant();
        return _guest.SendJsonAsync(
            HttpMethod.Post,
            $"/api/v1/public/booking-pages/{page.Slug}/bookings",
            new { start = start.ToString(), name = "Mia Guest", answers = new { mail = email, note = "Very private" } });
    }

    /// <summary>Books 09:00 some days ahead and returns the token.</summary>
    private async Task<string> BookAsync(PageRef page, int day = 7, string email = "guest@example.com")
    {
        using var response = await SendAsync(page, day, email);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (string)(await response.JsonAsync())["token"]!;
    }

    private async Task CustomerAsync(PageRef page, Guid booking, bool customer)
    {
        using var response = await _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page.Id}/bookings/{booking}/customer", new { customer });
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task CleanUpAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BookingGuestData>().CleanUpAsync(Ct);
    }

    private Task<List<Booking>> BookingsAsync() => _host.QueryAsync(db => db.Bookings.AsNoTracking().OrderBy(b => b.Id).ToListAsync(Ct));

    private Task<List<EventRevision>> RevisionsAsync(Guid eventId) => _host.QueryAsync(db => db.EventRevisions.AsNoTracking().Where(r => r.EventId == eventId).ToListAsync(Ct));

    private Task<Event> EventAsync() => _host.QueryAsync(db => db.Events.AsNoTracking().SingleAsync(Ct));

    private sealed record PageRef(Guid Id, string Slug);

    /// <summary>The test server has no connection, so no address either.</summary>
    private sealed class FixedAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
                return following(context);
            });
            next(app);
        };
    }
}
