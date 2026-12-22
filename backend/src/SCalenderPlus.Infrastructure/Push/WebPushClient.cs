using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Infrastructure.Net;

namespace SCalenderPlus.Infrastructure.Push;

/// <summary>
/// Sends web push messages (RFC 8030). Endpoints come from users, so the client reaches public addresses only
/// (<see cref="PublicHttpHandler"/>), and they are secret, so it writes no request logs and starts no HTTP activity.
/// </summary>
internal sealed class WebPushClient(HttpClient http, IOptions<WebPushOptions> options, IOptions<AppOptions> app, IClock clock) : IWebPushClient
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<bool> SendAsync(PushSubscription subscription, ReadOnlyMemory<byte> payload, Duration timeToLive, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var settings = options.Value;
        var endpoint = new Uri(subscription.Endpoint);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(WebPushCrypto.Encrypt(payload.Span, subscription.P256dh, subscription.Auth)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            WebPushCrypto.VapidHeader(endpoint, app.Value.PublicBaseUrl, settings.VapidPublicKey!, settings.VapidPrivateKey!, clock.Now()));
        request.Headers.Add("TTL", ((long)timeToLive.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("Urgency", "high"); // shown at once, also on a sleeping phone

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return false;
            }

            return response.IsSuccessStatusCode ? true : throw new WebPushException((int)response.StatusCode);
        }
        catch (HttpRequestException exception) when (AddressNotPublicException.IsCauseOf(exception))
        {
            return false; // not a push service
        }
    }
}
