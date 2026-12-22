using System.Globalization;
using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Import;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Infrastructure.Net;

namespace SCalenderPlus.IntegrationTests.Net;

/// <summary>Fetching external calendars from a local server (private networks allowed). No Docker.</summary>
public sealed class CalendarFetcherTests : IAsyncLifetime
{
    private readonly CalendarFetcher _fetcher = new(Options.Create(new OutboundOptions { AllowPrivateNetworks = true }));
    private WebApplication _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.MapGet("/ok", (HttpRequest request, HttpResponse response) =>
        {
            response.Headers.ETag = "\"v1\"";
            response.Headers.LastModified = "Tue, 01 Dec 2026 00:00:00 GMT";
            return request.Headers.IfNoneMatch == "\"v1\"" ? Results.StatusCode(304) : Results.Text("\uFEFFcalendar ü", "text/calendar", System.Text.Encoding.UTF8);
        });
        _server.MapGet("/status/{code:int}", (int code) => Results.StatusCode(code));
        _server.MapGet("/hop/{left:int}", (int left) => Results.Redirect(left == 0 ? "/ok" : "/hop/" + (left - 1).ToString(CultureInfo.InvariantCulture)));
        _server.MapGet("/to-file", (HttpResponse response) =>
        {
            response.StatusCode = 302;
            response.Headers.Location = "file:///etc/passwd";
        });
        _server.MapGet("/large", async (HttpResponse response) =>
        {
            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < 6; i++)
            {
                await response.Body.WriteAsync(chunk);
            }
        });
        _server.MapGet("/bomb", async (HttpResponse response) =>
        {
            response.Headers.ContentEncoding = "gzip";
            await using var gzip = new GZipStream(response.Body, CompressionLevel.Fastest);
            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < 6; i++)
            {
                await gzip.WriteAsync(chunk);
            }
        });
        await _server.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _fetcher.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task Returns_content_and_validators_and_asks_conditionally()
    {
        var first = await FetchAsync("/ok");
        Assert.Equal(("calendar ü", "\"v1\"", "Tue, 01 Dec 2026 00:00:00 GMT", (string?)null), (first.Content, first.ETag, first.LastModified, first.Error));

        var second = await _fetcher.FetchAsync(Address("/ok"), first.ETag, first.LastModified, Ct);
        Assert.Same(CalendarFetchResult.NotModified, second);
    }

    [Fact]
    public async Task Follows_three_redirects()
    {
        Assert.Equal("calendar ü", (await FetchAsync("/hop/2")).Content);
        Assert.Equal(IcsSyncErrors.Redirect, (await FetchAsync("/hop/3")).Error);
        Assert.Equal(IcsSyncErrors.Redirect, (await FetchAsync("/to-file")).Error);
    }

    [Theory]
    [InlineData("/status/401", IcsSyncErrors.AccessDenied)]
    [InlineData("/status/404", IcsSyncErrors.NotFound)]
    [InlineData("/status/410", IcsSyncErrors.NotFound)]
    [InlineData("/status/500", IcsSyncErrors.HttpError)]
    [InlineData("/status/304", IcsSyncErrors.HttpError)]
    [InlineData("/large", IcsSyncErrors.TooLarge)]
    [InlineData("/bomb", IcsSyncErrors.TooLarge)]
    public async Task Reports_failures(string path, string error)
    {
        Assert.True(IcsImportService.MaxBytes < 6 * 1024 * 1024);
        Assert.Equal(error, (await FetchAsync(path)).Error);
    }

    [Fact]
    public async Task Refuses_private_hosts_by_default_and_reports_unreachable_ones()
    {
        using var strict = new CalendarFetcher(Options.Create(new OutboundOptions()));
        Assert.Equal(IcsSyncErrors.BlockedAddress, (await strict.FetchAsync(Address("/ok"), null, null, Ct)).Error);
        Assert.Equal(IcsSyncErrors.Unreachable, (await _fetcher.FetchAsync(new Uri("http://127.0.0.1:1/"), null, null, Ct)).Error);
    }

    private Task<CalendarFetchResult> FetchAsync(string path) => _fetcher.FetchAsync(Address(path), null, null, Ct);

    private Uri Address(string path) => new(new Uri(_server.Urls.First()), path);
}
