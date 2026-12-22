using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using SCalendarPlus.IntegrationTests.Auth;
using SCalendarPlus.IntegrationTests.Groups;

namespace SCalendarPlus.IntegrationTests.CalDav;

/// <summary>A minimal calendar app: Basic auth with an app password, WebDAV methods and multistatus parsing.</summary>
internal sealed class CalDavClient(HttpClient http, Guid userId) : IDisposable
{
    public static readonly XNamespace D = "DAV:";
    public static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public Guid UserId { get; } = userId;

    public static async Task<(CalDavClient Dav, Guid PasswordId)> ConnectAsync(ApiTestHost host, HttpClient signedIn, Guid userId, string email)
    {
        using var response = await signedIn.SendJsonAsync(HttpMethod.Post, "/api/v1/app-passwords", new { name = "Phone" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.JsonAsync();
        return (new CalDavClient(Http(host, email, (string)body["password"]!), userId), (Guid)body["appPassword"]!["id"]!);
    }

    public static HttpClient Http(ApiTestHost host, string email, string password)
    {
        var http = host.CreateClient(csrfHeader: false);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{password}")));
        return http;
    }

    public string Home => $"/dav/calendars/{UserId}/";

    public string Calendar(Guid calendarId) => $"{Home}{calendarId}/";

    public async Task<HttpResponseMessage> SendAsync(string method, string path, string? body = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, body.StartsWith("BEGIN", StringComparison.Ordinal) ? "text/calendar" : "application/xml");
        }

        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await http.SendAsync(request, Ct);
    }

    public async Task<HttpStatusCode> StatusAsync(string method, string path, string? body = null, params (string Name, string Value)[] headers)
    {
        using var response = await SendAsync(method, path, body, headers);
        return response.StatusCode;
    }

    public Task<HttpStatusCode> PutAsync(string path, string ics, params (string Name, string Value)[] headers) => StatusAsync("PUT", path, ics, headers);

    /// <summary>GET (asserts 200) with folded lines joined.</summary>
    public async Task<(string Text, string ETag)> GetAsync(string path)
    {
        using var response = await SendAsync("GET", path);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return (text.Replace("\r\n ", string.Empty, StringComparison.Ordinal), response.Headers.ETag!.ToString());
    }

    /// <summary>A multistatus answer (asserts 207).</summary>
    public async Task<XElement> MultiStatusAsync(string method, string path, string body, string depth = "1")
    {
        using var response = await SendAsync(method, path, body, ("Depth", depth));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.MultiStatus, $"{(int)response.StatusCode}: {text}");
        return XElement.Parse(text);
    }

    public Task<XElement> PropFindAsync(string path, string properties, string depth = "0") =>
        MultiStatusAsync("PROPFIND", path, $"""<d:propfind {Namespaces}><d:prop>{properties}</d:prop></d:propfind>""", depth);

    public async Task<(IReadOnlyDictionary<string, bool> Changes, string Token)> SyncAsync(string path, string? token = null)
    {
        var result = await MultiStatusAsync("REPORT", path, $"""<d:sync-collection {Namespaces}><d:sync-token>{token}</d:sync-token><d:sync-level>1</d:sync-level><d:prop><d:getetag/></d:prop></d:sync-collection>""");
        return (
            result.Elements(D + "response").ToDictionary(r => r.Element(D + "href")!.Value, r => r.Element(D + "status") is null, StringComparer.Ordinal),
            result.Element(D + "sync-token")!.Value);
    }

    public const string Namespaces = """xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav" xmlns:cs="http://calendarserver.org/ns/" """;

    public static IReadOnlyList<string> Hrefs(XElement multistatus) => [.. multistatus.Elements(D + "response").Select(r => r.Element(D + "href")!.Value)];

    /// <summary>An object with one <c>VEVENT</c> per <paramref name="events"/> (its lines, without DTSTAMP and UID).</summary>
    public static string Ics(string uid, params string[] events)
    {
        var text = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Test//EN\r\n");
        foreach (var lines in events)
        {
            text.Append("BEGIN:VEVENT\r\nUID:").Append(uid).Append("\r\nDTSTAMP:20261001T000000Z\r\n")
                .Append(lines.ReplaceLineEndings("\r\n").Trim()).Append("\r\nEND:VEVENT\r\n");
        }

        return text.Append("END:VCALENDAR\r\n").ToString();
    }

    public void Dispose() => http.Dispose();
}
