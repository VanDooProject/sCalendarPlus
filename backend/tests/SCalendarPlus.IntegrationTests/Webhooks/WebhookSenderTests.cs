using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SCalendarPlus.Application.Subscriptions;
using SCalendarPlus.Application.Webhooks;
using SCalendarPlus.Infrastructure.Webhooks;

namespace SCalendarPlus.IntegrationTests.Webhooks;

/// <summary>Sending to a local server (private networks allowed). No Docker.</summary>
public sealed class WebhookSenderTests : IAsyncLifetime
{
    private static readonly Guid _id = Guid.CreateVersion7();

    private readonly WebhookSender _sender = new(Options.Create(new OutboundOptions { AllowPrivateNetworks = true }));
    private WebApplication _server = null!;
    private string? _received;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.MapPost("/ok", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            _received = string.Join('|', request.ContentType, request.Headers["Scal-Signature"], request.Headers["Scal-Delivery"], request.Headers["Scal-Event"], await reader.ReadToEndAsync(Ct));
            return Results.NoContent();
        });
        _server.MapPost("/moved", () => Results.Redirect("/ok", permanent: false, preserveMethod: true));
        _server.MapPost("/broken", () => Results.StatusCode(503));
        await _server.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _sender.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task Posts_the_body_with_its_signature()
    {
        Assert.Equal(new WebhookSendResult(204, null), await SendAsync(_sender, "/ok"));
        Assert.Equal($"application/json; charset=utf-8|t=1,v1=ab|{_id}|ping|{{\"ü\":1}}", _received);
    }

    [Fact]
    public async Task Anything_but_success_is_an_error_and_redirects_are_not_followed()
    {
        Assert.Equal(new WebhookSendResult(503, WebhookErrors.HttpError), await SendAsync(_sender, "/broken"));
        Assert.Equal(new WebhookSendResult(307, WebhookErrors.HttpError), await SendAsync(_sender, "/moved"));
        Assert.Null(_received);
        await _server.StopAsync(Ct);
        Assert.Equal(new WebhookSendResult(null, WebhookErrors.Unreachable), await SendAsync(_sender, "/ok"));
    }

    [Fact]
    public async Task Refuses_private_hosts_by_default()
    {
        using var strict = new WebhookSender(Options.Create(new OutboundOptions()));
        Assert.Equal(new WebhookSendResult(null, WebhookErrors.BlockedAddress), await SendAsync(strict, "/ok"));
        Assert.Null(_received);
    }

    private Task<WebhookSendResult> SendAsync(WebhookSender sender, string path) =>
        sender.SendAsync(new WebhookRequest(new Uri(new Uri(_server.Urls.First()), path), _id, "ping", "t=1,v1=ab", "{\"ü\":1}"), Ct);
}
