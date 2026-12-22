using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.WebImport;
using SCalenderPlus.Infrastructure.Net;

namespace SCalenderPlus.Infrastructure.WebImport;

/// <summary>
/// Downloads web pages for the import (docs/architecture/llm-import.md §2): public addresses only
/// (<see cref="PublicHttpHandler"/>), default ports, at most <see cref="MaxRedirects"/> redirects (each checked like
/// the first address), limited size and time, robots.txt respected.
/// </summary>
internal sealed partial class WebPageFetcher : IWebPageFetcher, IDisposable
{
    public const int MaxRedirects = 3;
    public const int MaxPageBytes = 3 * 1024 * 1024;

    /// <summary>RFC 9309 §2.5 asks for at least 500 KiB; what is beyond is ignored.</summary>
    private const int MaxRobotsBytes = 512 * 1024;
    private const int MaxCachedRobots = 1_000;

    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _totalTimeout = TimeSpan.FromSeconds(30);
    private static readonly Duration _robotsLifetime = Duration.FromHours(24);

    private readonly HttpClient _http;
    private readonly IClock _clock;
    private readonly ImportOptions _options;
    private readonly ConcurrentDictionary<string, (string Rules, Instant Until)> _robots = new(StringComparer.Ordinal);

    public WebPageFetcher(IOptions<ImportOptions> options, IClock clock)
        : this(options, clock, PublicHttpHandler.Create(_connectTimeout))
    {
    }

    internal WebPageFetcher(IOptions<ImportOptions> options, IClock clock, HttpMessageHandler handler)
    {
        _options = options.Value;
        _clock = clock;
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // the whole fetch has one deadline
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", _options.UserAgent);
    }

    public void Dispose() => _http.Dispose();

    public async Task<WebPage> FetchAsync(Uri url, string? etag, Instant? lastModified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_totalTimeout);
        try
        {
            return await FetchPageAsync(url, etag, lastModified, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (AddressNotPublicException.IsCauseOf(ex))
        {
            throw new ImportFailedException(ImportRunErrors.AddressNotAllowed, "The page is not on a public address.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ImportFailedException(ImportRunErrors.Unreachable, "The page did not answer in time.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new ImportFailedException(ImportRunErrors.Unreachable, "The page cannot be reached.", ex);
        }
    }

    private async Task<WebPage> FetchPageAsync(Uri url, string? etag, Instant? lastModified, CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            EnsureAllowed(url);
            await EnsureRobotsAllowAsync(url, cancellationToken).ConfigureAwait(false);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("text/html, application/xhtml+xml, text/plain;q=0.5");
            if (etag is not null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            if (lastModified is { } since)
            {
                request.Headers.IfModifiedSince = since.ToDateTimeOffset();
            }

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (RedirectTarget(response, url) is { } target)
            {
                if (redirects == MaxRedirects)
                {
                    throw new ImportFailedException(ImportRunErrors.HttpError, "The page redirects too often.");
                }

                url = target;
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new WebPage(null, url, etag, lastModified);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new ImportFailedException(ImportRunErrors.HttpError, $"The page answered with status {(int)response.StatusCode}.");
            }

            var type = response.Content.Headers.ContentType;
            EnsureReadable(type);
            var (bytes, truncated) = await ReadAsync(response, MaxPageBytes, cancellationToken).ConfigureAwait(false);
            if (truncated)
            {
                throw new ImportFailedException(ImportRunErrors.TooLarge, "The page is too large.");
            }

            var content = Decode(bytes, type);
            if (content.AsSpan().TrimStart("\uFEFF \r\n\t").StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            {
                throw CalendarFile();
            }

            return new WebPage(
                content,
                url,
                response.Headers.ETag?.ToString() is { Length: <= Core.WebImport.WebImportSource.ETagMaxLength } tag ? tag : null,
                response.Content.Headers.LastModified is { } modified ? Instant.FromDateTimeOffset(modified) : null);
        }
    }

    private void EnsureAllowed(Uri url)
    {
        if (url.Scheme is not ("http" or "https") || !url.IsDefaultPort || url.UserInfo.Length > 0 || _options.IsBlocked(url.IdnHost.TrimEnd('.')))
        {
            throw new ImportFailedException(ImportRunErrors.AddressNotAllowed, "The address may not be imported.");
        }
    }

    private static Uri? RedirectTarget(HttpResponseMessage response, Uri url) =>
        (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location
            ? new Uri(url, location)
            : null;

    private static void EnsureReadable(MediaTypeHeaderValue? type)
    {
        switch (type?.MediaType?.ToLowerInvariant())
        {
            case null or "text/html" or "application/xhtml+xml" or "text/plain":
                return;
            case "text/calendar":
                throw CalendarFile();
            default:
                throw new ImportFailedException(ImportRunErrors.UnsupportedContent, $"The address is no web page ({type.MediaType}).");
        }
    }

    private static ImportFailedException CalendarFile() =>
        new(ImportRunErrors.IsCalendarFile, "The address is a calendar file, not a web page.");

    private async Task EnsureRobotsAllowAsync(Uri url, CancellationToken cancellationToken)
    {
        var origin = url.GetLeftPart(UriPartial.Authority);
        if (!_robots.TryGetValue(origin, out var cached) || cached.Until <= _clock.GetCurrentInstant())
        {
            cached = (await FetchRobotsAsync(new Uri(origin + "/robots.txt"), cancellationToken).ConfigureAwait(false), _clock.GetCurrentInstant() + _robotsLifetime);
            if (_robots.Count >= MaxCachedRobots)
            {
                _robots.Clear();
            }

            _robots[origin] = cached;
        }

        if (!RobotsRules.IsAllowed(cached.Rules, _options.UserAgent.Split('/', 2)[0], url.PathAndQuery))
        {
            throw new ImportFailedException(ImportRunErrors.BlockedByRobots, "The site's robots.txt does not allow it.");
        }
    }

    /// <summary>RFC 9309 §2.3.1: no robots.txt (4xx) allows everything; a server error allows nothing for now.</summary>
    private async Task<string> FetchRobotsAsync(Uri url, CancellationToken cancellationToken)
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            EnsureAllowed(url);
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (RedirectTarget(response, url) is { } target)
            {
                url = target;
                continue;
            }

            if ((int)response.StatusCode >= 500)
            {
                throw new ImportFailedException(ImportRunErrors.HttpError, $"The site's robots.txt answered with status {(int)response.StatusCode}.");
            }

            return response.StatusCode == HttpStatusCode.OK
                ? Encoding.UTF8.GetString((await ReadAsync(response, MaxRobotsBytes, cancellationToken).ConfigureAwait(false)).Bytes)
                : string.Empty;
        }

        return string.Empty;
    }

    /// <summary>Reads the decompressed body up to a limit, whatever Content-Length says.</summary>
    private static async Task<(byte[] Bytes, bool Truncated)> ReadAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                var room = maxBytes - (int)buffer.Length;
                buffer.Write(chunk, 0, Math.Min(read, room));
                if (read > room)
                {
                    return (buffer.ToArray(), true);
                }
            }

            return (buffer.ToArray(), false);
        }
    }

    private static string Decode(byte[] bytes, MediaTypeHeaderValue? type)
    {
        var head = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        var name = type?.CharSet?.Trim('"', '\'') ?? (MetaCharset().Match(head) is { Success: true } m ? m.Groups[1].Value : null);
        using var reader = new StreamReader(new MemoryStream(bytes), FindEncoding(name), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd().Replace("\0", string.Empty, StringComparison.Ordinal);
    }

    private static Encoding FindEncoding(string? name)
    {
        if (name is null)
        {
            return Encoding.UTF8;
        }

        // Browsers read these as windows-1252, too.
        if (name.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) || name.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
        {
            name = "windows-1252";
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    [GeneratedRegex("""<meta[^>]+charset\s*=\s*["']?([\w-]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex MetaCharset();
}
