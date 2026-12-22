using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using SCalendarPlus.Application.Subscriptions;
using SCalendarPlus.Application.Webhooks;
using SCalendarPlus.Core.Webhooks;
using SCalendarPlus.Infrastructure.Net;

namespace SCalendarPlus.Infrastructure.Webhooks;

/// <summary>
/// <see cref="IWebhookSender"/> over <see cref="PublicHttpHandler"/>. Reads only the status of the response; redirects
/// count as errors. Never logs the URL.
/// </summary>
internal sealed class WebhookSender(IOptions<OutboundOptions> options) : IWebhookSender, IDisposable
{
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _totalTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _client = CreateClient(options.Value.AllowPrivateNetworks);

    public async Task<WebhookSendResult> SendAsync(WebhookRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_totalTimeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, request.Url)
        {
            Content = new StringContent(request.Body, Encoding.UTF8, "application/json"),
        };
        message.Headers.UserAgent.Add(new ProductInfoHeaderValue("sCalendarPlus", "1.0"));
        message.Headers.Add(WebhookSignature.HeaderName, request.Signature);
        message.Headers.Add("Scal-Delivery", request.DeliveryId.ToString());
        message.Headers.Add("Scal-Event", request.Type);
        try
        {
            using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return new WebhookSendResult((int)response.StatusCode, response.IsSuccessStatusCode ? null : WebhookErrors.HttpError);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WebhookSendResult(null, WebhookErrors.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return new WebhookSendResult(null, AddressNotPublicException.IsCauseOf(ex) ? WebhookErrors.BlockedAddress : WebhookErrors.Unreachable);
        }
    }

    public void Dispose() => _client.Dispose();

    private static HttpClient CreateClient(bool allowPrivateNetworks)
    {
        var handler = PublicHttpHandler.Create(_connectTimeout, allowPrivateNetworks);
        handler.ActivityHeadersPropagator = null; // no traces: URLs may carry secrets
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
