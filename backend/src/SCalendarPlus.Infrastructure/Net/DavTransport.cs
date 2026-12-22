using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Subscriptions;

namespace SCalendarPlus.Infrastructure.Net;

/// <summary>
/// <see cref="IDavTransport"/> over <see cref="PublicHttpHandler"/> with Basic auth. Unencrypted http only where
/// private networks are allowed. Redirects (at most <see cref="MaxRedirects"/>) keep the method and body and are
/// followed only to where the password may go (<see cref="DavUrl.MaySendCredentials"/>). Never logs or reports URLs.
/// </summary>
internal sealed class DavTransport(IOptions<OutboundOptions> options) : IDavTransport, IDisposable
{
    public const int MaxRedirects = 5;

    /// <summary>Largest answer after decompression: a listing of 10,000 events, or a batch of large ones.</summary>
    public const int MaxBytes = 32 * 1024 * 1024;

    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _client = CreateClient(options.Value.AllowPrivateNetworks);

    public async Task<DavResponse> SendAsync(DavCredentials credentials, DavRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(request);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            return await FollowAsync(credentials, request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.Timeout);
        }
        catch (HttpRequestException ex)
        {
            // Without the inner exception: its message names the host.
            throw new RemoteCalendarUnreachableException(AddressNotPublicException.IsCauseOf(ex) ? CalDavErrors.BlockedAddress : CalDavErrors.Unreachable);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.Unreachable);
        }
    }

    public void Dispose() => _client.Dispose();

    private static HttpClient CreateClient(bool allowPrivateNetworks)
    {
        var handler = PublicHttpHandler.Create(_connectTimeout, allowPrivateNetworks);
        handler.ActivityHeadersPropagator = null;
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // SendAsync limits the total time
    }

    private async Task<DavResponse> FollowAsync(DavCredentials credentials, DavRequest source, CancellationToken cancellationToken)
    {
        var url = source.Url;
        for (var redirects = 0; ; redirects++)
        {
            if (!DavUrl.IsAllowed(url, options.Value.AllowPrivateNetworks))
            {
                throw new RemoteCalendarUnreachableException(CalDavErrors.Redirect);
            }

            using var request = Build(credentials, source, url);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects == MaxRedirects
                    || response.Headers.Location is not { } location
                    || !Uri.TryCreate(url, location, out var next)
                    || !DavUrl.MaySendCredentials(source.Url, next))
                {
                    throw new RemoteCalendarUnreachableException(CalDavErrors.Redirect);
                }

                url = next;
                continue;
            }

            var body = response.IsSuccessStatusCode ? await ReadAsync(response, cancellationToken).ConfigureAwait(false) : string.Empty;
            return new DavResponse((int)response.StatusCode, url, body, response.Headers.TryGetValues("ETag", out var etags) ? etags.FirstOrDefault() : null);
        }
    }

    private static HttpRequestMessage Build(DavCredentials credentials, DavRequest source, Uri url)
    {
        var request = new HttpRequestMessage(new HttpMethod(source.Method), url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Password}")));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("sCalendarPlus", "1.0"));
        if (source.Depth is not null)
        {
            request.Headers.TryAddWithoutValidation("Depth", source.Depth);
        }

        if (source.IfMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", source.IfMatch);
        }

        if (source.IfNoneMatchAny)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        }

        if (source.Body is not null)
        {
            request.Content = new StringContent(source.Body, Encoding.UTF8, source.ContentType);
        }

        return request;
    }

    private static async Task<string> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    throw new RemoteCalendarUnreachableException(CalDavErrors.TooLarge);
                }

                buffer.Write(chunk, 0, read);
            }
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
    }
}
