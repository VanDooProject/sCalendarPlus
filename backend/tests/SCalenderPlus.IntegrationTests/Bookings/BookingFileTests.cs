using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Storage;
using SCalenderPlus.IntegrationTests.Auth;
using SCalenderPlus.IntegrationTests.Calendars;
using SCalenderPlus.IntegrationTests.Events;
using SCalenderPlus.IntegrationTests.Groups;
using SCalenderPlus.IntegrationTests.Infrastructure;
using SCalenderPlus.IntegrationTests.Problems;

namespace SCalenderPlus.IntegrationTests.Bookings;

/// <summary>Files of guests (docs/architecture/booking.md §3 and §5) with a real S3-compatible server.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BookingFileTests(PostgresFixture postgres, S3Fixture s3) : IAsyncLifetime
{
    private static readonly string[] _weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
    private static readonly byte[] _pdf = Encoding.UTF8.GetBytes("%PDF-1.7 the guest's secret plan");
    private static readonly object _files = new { key = "plan", type = "file", label = "Plan" };
    private static readonly string[] _unknown = ["made-up"];
    private static readonly string[] _tooMany = ["a", "b", "c", "d"];
    private readonly MutableClock _clock = new();
    private string _bucket = string.Empty;
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private string _email = null!;
    private HttpClient _guest = null!;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var storage = new Dictionary<string, string?>();
        _bucket = await s3.ConfigureAsync(storage);
        await StartAsync(s =>
        {
            foreach (var (key, value) in storage)
            {
                s[key] = value;
            }

            s["Booking:Files:MaxMegabytes"] = "1";
            s["Booking:Files:MaxPendingPerPage"] = "4";
        });
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        _guest.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Files_are_stored_encrypted_and_only_managers_download_them()
    {
        var page = await PageAsync();
        var form = await JsonAsync(_guest, $"/api/v1/public/booking-pages/{page.Slug}");
        Assert.Equal((3, 1024 * 1024, 14), ((int)form["files"]!["maxCount"]!, (int)form["files"]!["maxBytes"]!, (int)form["files"]!["days"]!));

        var token = await UploadedAsync(page, "../../Plan für Mia.pdf");
        await BookAsync(page, new { plan = new[] { token } });

        var stored = Assert.Single(await s3.ObjectsAsync(_bucket));
        using var raw = await s3.Client.GetObjectAsync(_bucket, stored, Ct);
        using var reader = new StreamReader(raw.ResponseStream, Encoding.Latin1);
        Assert.DoesNotContain("secret", await reader.ReadToEndAsync(Ct), StringComparison.Ordinal);

        var booking = await BookingAsync(page);
        var file = booking["answers"]![0]!["files"]![0]!;
        Assert.Equal(("Plan für Mia.pdf", _pdf.Length, true), ((string)file["name"]!, (int)file["size"]!, (bool)file["available"]!));
        Assert.Equal("Plan für Mia.pdf", (string)booking["answers"]![0]!["text"]!);

        var url = $"/api/v1/booking-pages/{page.Id}/bookings/{booking["id"]}/files/{file["id"]}";
        using var download = await _olga.GetAsync(url, Ct);
        Assert.Equal(_pdf, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(("application/pdf", "attachment"), (download.Content.Headers.ContentType!.MediaType, download.Content.Headers.ContentDisposition!.DispositionType));
        Assert.Equal("nosniff", Assert.Single(download.Headers.GetValues("X-Content-Type-Options")));

        using var anonymous = await _guest.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var stranger = ApiTestHost.UniqueEmail("sam");
        await _host.CreateUserAsync(stranger);
        using var sam = await _host.SignedInClientAsync(stranger);
        using var hidden = await sam.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        // Through another page of one's own neither.
        var other = await PageAsync();
        using var wrong = await _olga.GetAsync(url.Replace(page.Id.ToString(), other.Id.ToString(), StringComparison.Ordinal), Ct);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
    }

    [Fact]
    public async Task Only_small_files_of_known_types_for_file_fields_are_taken()
    {
        var page = await PageAsync(new { key = "note", type = "text", label = "Note" });
        await RefusedAsync(page, "plan", Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "file");
        await RefusedAsync(page, "plan", [], "file");
        await RefusedAsync(page, "plan", [.. _pdf, .. new byte[1024 * 1024]], "file");
        await RefusedAsync(page, "note", _pdf, "field");
        await RefusedAsync(page, "nothing", _pdf, "field");
        Assert.Empty(await s3.ObjectsAsync(_bucket));

        for (var i = 0; i < 4; i++)
        {
            await UploadedAsync(page);
        }

        using var full = await UploadAsync(page, "plan", _pdf);
        await ProblemResponse.AssertProblemAsync(full, HttpStatusCode.TooManyRequests, ErrorCodes.RateLimited);
    }

    [Fact]
    public async Task A_booking_takes_each_upload_of_its_page_and_field_once()
    {
        var page = await PageAsync(new { key = "plan2", type = "file", label = "Another" }, required: true);
        var token = await UploadedAsync(page);
        await InvalidAsync(page, new { });
        await InvalidAsync(page, new { plan = "text" });
        await InvalidAsync(page, new { plan = new[] { token, token } });
        await InvalidAsync(page, new { plan = _unknown });
        await InvalidAsync(page, new { plan2 = new[] { token }, plan = new[] { token } }, "plan2");
        await InvalidAsync(await PageAsync(), new { plan = new[] { token } });
        await InvalidAsync(page, new { plan = _tooMany });

        await BookAsync(page, new { plan = new[] { token } });
        await InvalidAsync(page, new { plan = new[] { token } });

        var late = await UploadedAsync(page);
        _clock.Advance(Duration.FromHours(3));
        await InvalidAsync(page, new { plan = new[] { late } });
    }

    [Fact]
    public async Task Files_are_deleted_14_days_after_the_appointment_and_unused_ones_after_two_hours()
    {
        var page = await PageAsync();
        await BookAsync(page, new { plan = new[] { await UploadedAsync(page) } });
        await UploadedAsync(page);
        await CleanUpAsync();
        Assert.Equal(2, (await s3.ObjectsAsync(_bucket)).Count);

        _clock.Advance(Duration.FromHours(3));
        await CleanUpAsync();
        Assert.Single(await s3.ObjectsAsync(_bucket));

        // The appointment is a week ahead, then moved by ten days.
        await _host.QueryAsync(db => db.Events.ExecuteUpdateAsync(s => s.SetProperty(e => e.StartUtc, e => e.StartUtc + Duration.FromDays(10)).SetProperty(e => e.EndUtc, e => e.EndUtc + Duration.FromDays(10)), Ct));
        _clock.Advance(Duration.FromDays(30));
        await CleanUpAsync();
        Assert.Single(await s3.ObjectsAsync(_bucket));

        _clock.Advance(Duration.FromDays(2));
        await CleanUpAsync();
        Assert.Empty(await s3.ObjectsAsync(_bucket));
        _olga.Dispose(); // the session has expired
        _olga = await _host.SignedInClientAsync(_email);
        var file = (await BookingAsync(page))["answers"]![0]!["files"]![0]!;
        Assert.False((bool)file["available"]!); // the booking and the name of the file are still there
    }

    [Theory]
    [InlineData("guest")]
    [InlineData("page")]
    [InlineData("calendar")]
    public async Task Deleting_what_they_belong_to_deletes_the_files(string what)
    {
        var page = await PageAsync();
        await BookAsync(page, new { plan = new[] { await UploadedAsync(page) } });
        if (what == "calendar")
        {
            await _host.QueryAsync(db => db.Calendars.Where(c => c.Id == _calendar).ExecuteDeleteAsync(Ct));
        }
        else
        {
            var path = what == "page" ? string.Empty : $"/bookings/{(await BookingAsync(page))["id"]}";
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/booking-pages/{page.Id}{path}");
            request.Headers.TryAddWithoutValidation("If-Match", "*");
            using var response = await _olga.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(1, await _host.QueryAsync(db => db.Set<SCalenderPlus.Infrastructure.Jobs.Job>().CountAsync(j => j.Type == BookingRetentionJobHandler.JobType, Ct)));
        }

        await CleanUpAsync();
        Assert.Empty(await s3.ObjectsAsync(_bucket));
        Assert.Equal(0, await _host.QueryAsync(db => db.BookingFiles.CountAsync(Ct)));
    }

    [Fact]
    public async Task While_the_storage_is_down_uploads_fail_and_cleaning_up_is_tried_again()
    {
        await DisposeAsync();
        var broken = new BrokenStorage();
        await StartAsync(_ => { }, s => s.AddSingleton<IFileStorage>(broken));
        var page = await PageAsync();
        using var response = await UploadAsync(page, "plan", _pdf);
        await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, ErrorCodes.ServiceUnavailable);

        _clock.Advance(Duration.FromHours(3));
        await Assert.ThrowsAsync<FileStorageException>(CleanUpAsync);
        Assert.Equal(1, await _host.QueryAsync(db => db.BookingFiles.CountAsync(Ct)));
        broken.Down = false;
        await CleanUpAsync();
        Assert.Equal(0, await _host.QueryAsync(db => db.BookingFiles.CountAsync(Ct)));
    }

    [Fact]
    public async Task Without_storage_there_are_no_file_fields()
    {
        await DisposeAsync();
        await StartAsync(_ => { });
        using var refused = await SaveAsync(new { fields = new[] { _files } });
        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.NotNull(problem["errors"]!["fields[0].type"]);
        using var plain = await SaveAsync(new { });
        Assert.Null((await plain.JsonAsync())["files"]);
    }

    [Fact]
    public async Task Remote_only_pages_take_no_files()
    {
        var page = await PageAsync();
        await _host.QueryAsync(db => db.BookingPages.ExecuteUpdateAsync(s => s.SetProperty(p => p.RemoteOnly, true), Ct));
        using var refused = await SaveAsync(new { fields = new[] { _files }, remoteOnly = true }, page.Id);
        var problem = await ProblemResponse.AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.NotNull(problem["errors"]!["fields[0].type"]);
    }

    private async Task StartAsync(Action<Dictionary<string, string?>> configure, Action<IServiceCollection>? services = null)
    {
        _host = await ApiTestHost.StartAsync(postgres, configure, s =>
        {
            s.AddSingleton<IClock>(_clock);
            services?.Invoke(s);
        });
        _email = ApiTestHost.UniqueEmail("olga");
        await _host.CreateUserAsync(_email);
        _olga = await _host.SignedInClientAsync(_email);
        _calendar = await _olga.CreateCalendarAsync();
        _guest = _host.CreateClient();
    }

    private Task<HttpResponseMessage> SaveAsync(object overrides, Guid? id = null)
    {
        var settings = JsonSerializer.SerializeToNode(new
        {
            calendarId = _calendar,
            title = "First call",
            timeZone = "Europe/Berlin",
            durationMinutes = 60,
            weeklyHours = _weekdays.Select(day => new { day, start = "09:00", end = "17:00" }),
        })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(overrides)!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return id is { } page
            ? _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{page}", settings, "*")
            : _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", settings);
    }

    private async Task<PageRef> PageAsync(object? more = null, bool required = false)
    {
        object plan = new { key = "plan", type = "file", label = "Plan", required };
        using var response = await SaveAsync(new { fields = more is null ? [plan] : new[] { plan, more } });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return new PageRef((Guid)body["id"]!, (string)body["slug"]!);
    }

    private async Task<HttpResponseMessage> UploadAsync(PageRef page, string field, byte[] content, string name = "plan.pdf")
    {
        using var form = new MultipartFormDataContent { { new StringContent(field), "field" }, { new ByteArrayContent(content), "file", name } };
        return await _guest.PostAsync($"/api/v1/public/booking-pages/{page.Slug}/files", form, Ct);
    }

    private async Task<string> UploadedAsync(PageRef page, string name = "plan.pdf")
    {
        using var response = await UploadAsync(page, "plan", _pdf, name);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (string)(await response.JsonAsync())["token"]!;
    }

    private async Task RefusedAsync(PageRef page, string field, byte[] content, string error)
    {
        using var response = await UploadAsync(page, field, content);
        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.NotNull(problem["errors"]![error]);
    }

    private Task<HttpResponseMessage> SendAsync(PageRef page, object answers)
    {
        var zone = DateTimeZoneProviders.Tzdb["Europe/Berlin"];
        var start = _clock.GetCurrentInstant().InZone(zone).Date.PlusDays(7).At(new LocalTime(9, 0)).InZoneStrictly(zone).ToInstant();
        return _guest.SendJsonAsync(HttpMethod.Post, $"/api/v1/public/booking-pages/{page.Slug}/bookings", new { start = start.ToString(), name = "Mia Guest", answers });
    }

    private async Task BookAsync(PageRef page, object answers)
    {
        using var response = await SendAsync(page, answers);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task InvalidAsync(PageRef page, object answers, string field = "plan")
    {
        using var response = await SendAsync(page, answers);
        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.ValidationFailed);
        Assert.NotNull(problem["errors"]![$"answers.{field}"]);
    }

    private static async Task<JsonNode> JsonAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.JsonAsync();
    }

    private async Task<JsonNode> BookingAsync(PageRef page) =>
        Assert.Single((await JsonAsync(_olga, $"/api/v1/booking-pages/{page.Id}/bookings"))["items"]!.AsArray())!;

    private async Task CleanUpAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BookingGuestData>().CleanUpAsync(Ct);
    }

    private sealed record PageRef(Guid Id, string Slug);

    private sealed class BrokenStorage : IFileStorage
    {
        public bool Down { get; set; } = true;

        public bool Enabled => true;

        public Task PutAsync(string key, byte[] content, CancellationToken cancellationToken = default) => Answer();

        public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);

        public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Answer();

        private Task Answer() => Down ? Task.FromException(new FileStorageException("Down.")) : Task.CompletedTask;
    }
}
