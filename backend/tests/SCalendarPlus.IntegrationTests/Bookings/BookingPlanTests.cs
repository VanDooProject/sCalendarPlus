using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Storage;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Infrastructure.Persistence;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Calendars;
using SCalendarPlus.IntegrationTests.Events;
using SCalendarPlus.IntegrationTests.Groups;
using SCalendarPlus.IntegrationTests.Infrastructure;
using SCalendarPlus.IntegrationTests.Problems;

namespace SCalendarPlus.IntegrationTests.Bookings;

/// <summary>Complex booking forms and remote-only pages are paid (docs/product/plans.md): everyone here is on Free.</summary>
[Trait(PostgresFixture.Category, PostgresFixture.Docker)]
public sealed class BookingPlanTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly object _kind = new { key = "kind", type = "select", label = "Kind", options = new[] { new { key = "private", label = "Private" }, new { key = "company", label = "Company" } } };
    private static readonly object _vat = new { key = "vat", type = "text", label = "VAT id", showIf = new { field = "kind", options = new[] { "company" } } };
    private ApiTestHost _host = null!;
    private HttpClient _olga = null!;
    private Guid _olgaId;
    private Guid _calendar;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(postgres, s => (s["Billing:Provider"], s["Plans:TrialDays"]) = ("stripe", "0"), s => s.AddSingleton<IFileStorage, MemoryStorage>());
        var email = ApiTestHost.UniqueEmail("olga");
        _olgaId = await _host.CreateUserAsync(email);
        _olga = await _host.SignedInClientAsync(email);
        _calendar = await _olga.CreateCalendarAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _olga.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Free_has_three_fields_of_any_type_and_hidden_ones_do_not_count()
    {
        object[] three = [_kind, new { key = "tel", type = "phone", label = "Phone" }, new { key = "bill", type = "billing_address", label = "Billing" }];
        await SavedAsync(null, new { fields = three.Append(new { key = "later", type = "text", label = "Later", hidden = true }) });

        await RefusedAsync(null, new { fields = three.Append(Text("c")) }, "booking_form_fields", 3);
    }

    [Fact]
    public async Task Flows_are_paid()
    {
        var page = await SavedAsync(null, new { fields = new[] { _kind } });

        await RefusedAsync(page, new { fields = new[] { _kind, _vat } }, "booking_form_flows", 0);
    }

    [Fact]
    public async Task File_uploads_are_paid() =>
        await RefusedAsync(null, new { fields = new[] { new { key = "plan", type = "file", label = "Plan" } } }, "booking_form_files", 0);

    [Fact]
    public async Task Remote_only_pages_are_paid()
    {
        var link = await SeedLinkAsync();
        await RefusedAsync(null, new { remoteOnly = true, remoteCalendarId = link }, "remote_booking_pages", 0);
        var page = await SavedAsync(null, new { });
        await RefusedAsync(page, new { remoteOnly = true, remoteCalendarId = link }, "remote_booking_pages", 0);

        // From the time of a paid plan: it stays and can still be changed, but not be chosen again.
        await _host.QueryAsync(db => db.BookingPages.ExecuteUpdateAsync(s => s.SetProperty(p => p.RemoteOnly, true).SetProperty(p => p.RemoteLinkId, link), Ct));
        await SavedAsync(page, new { title = "New", remoteOnly = true, remoteCalendarId = link });
        await SavedAsync(page, new { });
        await RefusedAsync(page, new { remoteOnly = true, remoteCalendarId = link }, "remote_booking_pages", 0);
    }

    private static object Text(string key) => new { key, type = "text", label = key };

    private Task<HttpResponseMessage> SaveAsync(Guid? page, object overrides)
    {
        var settings = JsonSerializer.SerializeToNode(new { calendarId = _calendar, title = "First call", timeZone = "Europe/Berlin", durationMinutes = 60 })!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(overrides)!.AsObject())
        {
            settings[key] = value?.DeepClone();
        }

        return page is { } id
            ? _olga.SendJsonAsync(HttpMethod.Put, $"/api/v1/booking-pages/{id}", settings, "*")
            : _olga.SendJsonAsync(HttpMethod.Post, "/api/v1/booking-pages", settings);
    }

    private async Task<Guid> SavedAsync(Guid? page, object overrides)
    {
        using var response = await SaveAsync(page, overrides);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (Guid)(await response.JsonAsync())["id"]!;
    }

    private async Task RefusedAsync(Guid? page, object overrides, string limit, int max)
    {
        using var response = await SaveAsync(page, overrides);
        var problem = await ProblemResponse.AssertProblemAsync(response, HttpStatusCode.PaymentRequired, ErrorCodes.PlanLimitReached);
        Assert.Equal((limit, max, "free"), ((string)problem["limit"]!["key"]!, (int)problem["limit"]!["max"]!, (string)problem["plan"]!));
    }

    private async Task<Guid> SeedLinkAsync()
    {
        await using var scope = _host.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = new CalDavConnection
        {
            Id = Guid.CreateVersion7(),
            UserId = _olgaId,
            Name = "Provider",
            ServerUrl = "https://127.0.0.1/",
            Username = "olga",
            ProtectedPassword = scope.ServiceProvider.GetRequiredService<ICredentialProtector>().Protect("secret"),
        };
        connection.Links.Add(new CalDavLink { Id = Guid.CreateVersion7(), Url = "https://127.0.0.1/c/", Name = "Work", Mode = CalDavLinkMode.LiveOnly });
        db.CalDavConnections.Add(connection);
        await db.SaveChangesAsync(Ct);
        return connection.Links[0].Id;
    }
}
