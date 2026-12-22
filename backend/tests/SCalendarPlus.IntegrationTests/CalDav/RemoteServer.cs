using System.Net.Http.Headers;
using System.Text;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.IntegrationTests.Auth;

namespace SCalendarPlus.IntegrationTests.CalDav;

/// <summary>
/// An external CalDAV server for client tests: our own, in a second host with its own database. Requests go through
/// the in-memory test server; <see cref="Down"/> and <see cref="Before"/> simulate failures and races.
/// </summary>
internal sealed class RemoteServer(ApiTestHost remote) : IDavTransport, IDisposable
{
    private readonly HttpClient _http = remote.CreateClient(csrfHeader: false);

    public static Uri Url { get; } = new("https://localhost/dav/");

    public bool Down { get; set; }

    /// <summary>Runs before a request is sent.</summary>
    public Func<DavRequest, Task>? Before { get; set; }

    public List<string> Methods { get; } = [];

    public async Task<DavResponse> SendAsync(DavCredentials credentials, DavRequest request, CancellationToken cancellationToken = default)
    {
        if (Down)
        {
            throw new RemoteCalendarUnreachableException();
        }

        Methods.Add(request.Method);
        if (Before is { } before)
        {
            await before(request);
        }

        using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Username}:{credentials.Password}")));
        foreach (var (name, value) in new[] { ("Depth", request.Depth), ("If-Match", request.IfMatch), ("If-None-Match", request.IfNoneMatchAny ? "*" : null) })
        {
            if (value is not null)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }
        }

        if (request.Body is not null)
        {
            message.Content = new StringContent(request.Body, Encoding.UTF8, request.ContentType);
        }

        using var response = await _http.SendAsync(message, cancellationToken);
        if (response.Headers.Location is { } location && (int)response.StatusCode is >= 300 and < 400)
        {
            return await SendAsync(credentials, request with { Url = new Uri(request.Url, location) }, cancellationToken);
        }

        return new DavResponse((int)response.StatusCode, request.Url, await response.Content.ReadAsStringAsync(cancellationToken), response.Headers.ETag?.ToString());
    }

    public void Dispose() => _http.Dispose();
}
