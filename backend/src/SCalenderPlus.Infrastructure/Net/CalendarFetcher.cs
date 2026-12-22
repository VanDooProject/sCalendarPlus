using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Import;
using SCalenderPlus.Application.Subscriptions;

namespace SCalenderPlus.Infrastructure.Net;

/// <summary>
/// <see cref="ICalendarFetcher"/> over <see cref="PublicHttpHandler"/>: at most <see cref="MaxRedirects"/> redirects,
/// each checked like the first URL and never from https to http, <see cref="IcsImportService.MaxBytes"/> after
/// decompression and 30 seconds in total. Never logs or reports the URL.
/// </summary>
internal sealed class CalendarFetcher(IOptions<OutboundOptions> options) : ICalendarFetcher, IDisposable
{
    public const int MaxRedirects = 3;

    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _totalTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _client = CreateClient(options.Value.AllowPrivateNetworks);

    public async Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, string? lastModified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_totalTimeout);
        try
        {
            return await FollowAsync(url, etag, lastModified, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CalendarFetchResult.Failed(IcsSyncErrors.Timeout);
        }
        catch (HttpRequestException ex)
        {
            return CalendarFetchResult.Failed(AddressNotPublicException.IsCauseOf(ex) ? IcsSyncErrors.BlockedAddress : IcsSyncErrors.Unreachable);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return CalendarFetchResult.Failed(IcsSyncErrors.Unreachable); // broken off or wrongly compressed body
        }
    }

    public void Dispose() => _client.Dispose();

    private static HttpClient CreateClient(bool allowPrivateNetworks)
    {
        var handler = PublicHttpHandler.Create(_connectTimeout, allowPrivateNetworks);
        handler.ActivityHeadersPropagator = null; // no traces of these requests: the URLs carry secrets
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // FetchAsync limits the total time
    }

    private async Task<CalendarFetchResult> FollowAsync(Uri url, string? etag, string? lastModified, CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/calendar"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.1));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("sCalendarPlus", "1.0"));
            if (etag is not null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            if (lastModified is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
            }

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await ReadAsync(response, cancellationToken).ConfigureAwait(false);
                case HttpStatusCode.NotModified when etag is not null || lastModified is not null:
                    return CalendarFetchResult.NotModified;
                case HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect:
                    if (redirects == MaxRedirects
                        || response.Headers.Location is not { } location
                        || !Uri.TryCreate(url, location, out var next)
                        || !IcsUrl.IsAllowed(next, options.Value.AllowPrivateNetworks)
                        || (url.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps))
                    {
                        return CalendarFetchResult.Failed(IcsSyncErrors.Redirect);
                    }

                    url = next;
                    break;
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    return CalendarFetchResult.Failed(IcsSyncErrors.AccessDenied);
                case HttpStatusCode.NotFound or HttpStatusCode.Gone:
                    return CalendarFetchResult.Failed(IcsSyncErrors.NotFound);
                default:
                    return CalendarFetchResult.Failed(IcsSyncErrors.HttpError);
            }
        }
    }

    private static async Task<CalendarFetchResult> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > IcsImportService.MaxBytes)
        {
            return CalendarFetchResult.Failed(IcsSyncErrors.TooLarge);
        }

        using var buffer = new MemoryStream();
        var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > IcsImportService.MaxBytes)
                {
                    return CalendarFetchResult.Failed(IcsSyncErrors.TooLarge);
                }

                buffer.Write(chunk, 0, read);
            }
        }

        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            bytes = bytes[Encoding.UTF8.Preamble.Length..];
        }

        var latin1 = string.Equals(response.Content.Headers.ContentType?.CharSet?.Trim('"'), "iso-8859-1", StringComparison.OrdinalIgnoreCase);
        return CalendarFetchResult.Fetched(
            (latin1 ? Encoding.Latin1 : Encoding.UTF8).GetString(bytes),
            Header(response.Headers, "ETag"),
            Header(response.Content.Headers, "Last-Modified"));
    }

    /// <summary>The raw header value, sent back as is; unreasonably long ones are not worth storing.</summary>
    private static string? Header(HttpHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) && values.FirstOrDefault() is { Length: > 0 and <= Core.Calendars.IcsSubscription.ValidatorMaxLength } value ? value : null;
}
