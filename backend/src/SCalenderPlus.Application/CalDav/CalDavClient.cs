using System.Text;
using System.Xml;
using System.Xml.Linq;
using NodaTime;
using SCalenderPlus.Application.Feeds;

namespace SCalenderPlus.Application.CalDav;

/// <summary>A calendar found on an external server.</summary>
/// <param name="ReadOnly">The server says that the account may not change it.</param>
public sealed record RemoteCalendar(Uri Url, string Name, string? Color, bool ReadOnly);

/// <summary>A resource of a remote calendar; <paramref name="Text"/> is null when it was only listed.</summary>
public sealed record RemoteObject(string Href, string? ETag, string? Text = null);

/// <summary>
/// The client side of CalDAV (RFC 4791): discovery, listing, reading and writing. It uses the plain subset every
/// server has (ctag, etag listing, <c>calendar-multiget</c>) and no <c>sync-collection</c>, which servers implement
/// too differently. Failures are <see cref="RemoteCalendarUnreachableException"/> and
/// <see cref="RemoteCalendarAccessDeniedException"/>.
/// </summary>
public sealed class CalDavClient(IDavTransport transport)
{
    /// <summary>Events per <c>calendar-multiget</c>.</summary>
    public const int BatchSize = 50;

    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace CS = "http://calendarserver.org/ns/";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    /// <summary>
    /// The calendars of the account, from any address people have at hand: the server, the principal, the home or one
    /// calendar.
    /// </summary>
    public async Task<IReadOnlyList<RemoteCalendar>> DiscoverAsync(DavCredentials credentials, Uri server, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        RemoteCalendarAccessDeniedException? denied = null;
        RemoteCalendarUnreachableException? failure = null;
        foreach (var start in new[] { server, new Uri(server, "/.well-known/caldav"), new Uri(server, "/") }.Distinct())
        {
            try
            {
                if (await DiscoverFromAsync(credentials, start, cancellationToken).ConfigureAwait(false) is { Count: > 0 } found)
                {
                    return found;
                }
            }
            catch (RemoteCalendarAccessDeniedException ex)
            {
                denied ??= ex;
            }
            catch (RemoteCalendarUnreachableException ex) when (ex.Message is not (CalDavErrors.Timeout or CalDavErrors.BlockedAddress or CalDavErrors.Unreachable))
            {
                failure ??= ex;
            }
        }

        throw denied ?? (Exception)new RemoteCalendarUnreachableException(failure?.Message ?? CalDavErrors.NotCalDav);
    }

    /// <summary>The collection's version tag, or null when the server has none.</summary>
    public async Task<string?> CTagAsync(DavCredentials credentials, Uri calendar, CancellationToken cancellationToken = default)
    {
        var items = await PropFindAsync(credentials, calendar, "0", [CS + "getctag", D + "sync-token"], cancellationToken).ConfigureAwait(false);
        var properties = First(items.Items)?.Properties;
        return Text(properties, CS + "getctag") ?? Text(properties, D + "sync-token");
    }

    /// <summary>Address and version of every event of the calendar.</summary>
    public async Task<IReadOnlyList<RemoteObject>> ListAsync(DavCredentials credentials, Uri calendar, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var (url, items) = await PropFindAsync(credentials, calendar, "1", [D + "getetag", D + "resourcetype", D + "getcontenttype"], cancellationToken).ConfigureAwait(false);
        return [.. items
            .Where(i => i.Properties.GetValueOrDefault(D + "resourcetype")?.Element(D + "collection") is null
                && i.Href.TrimEnd('/') != url.AbsolutePath.TrimEnd('/')
                && Text(i.Properties, D + "getcontenttype") is var type && (type is null || type.Contains("calendar", StringComparison.OrdinalIgnoreCase)) && type?.Contains("vtodo", StringComparison.OrdinalIgnoreCase) != true)
            .Select(i => new RemoteObject(i.Href, Text(i.Properties, D + "getetag")))
            .DistinctBy(i => i.Href, StringComparer.Ordinal)];
    }

    /// <summary>The content of up to <see cref="BatchSize"/> events; those that are gone meanwhile are missing.</summary>
    public async Task<IReadOnlyList<RemoteObject>> ReadAsync(DavCredentials credentials, Uri calendar, IReadOnlyCollection<string> hrefs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(hrefs);
        if (hrefs.Count == 0)
        {
            return [];
        }

        var found = new List<RemoteObject>();
        var body = new XElement(C + "calendar-multiget", Prop([D + "getetag", C + "calendar-data"]), hrefs.Select(h => new XElement(D + "href", h)));
        var response = await transport.SendAsync(credentials, new DavRequest("REPORT", calendar, Document(body), Depth: "1"), cancellationToken).ConfigureAwait(false);
        if (response.Status == 207)
        {
            found.AddRange(Objects(response));
        }
        else if (response.Status == 401)
        {
            throw new RemoteCalendarAccessDeniedException();
        }

        // Servers without (complete) multiget: one by one.
        foreach (var href in hrefs.Except(found.Select(f => f.Href), StringComparer.Ordinal).ToList())
        {
            if (await GetAsync(credentials, calendar, href, cancellationToken).ConfigureAwait(false) is { } item)
            {
                found.Add(item);
            }
        }

        return found;
    }

    /// <summary>One event with the version that <c>If-Match</c> needs, or null when it is gone.</summary>
    public async Task<RemoteObject?> GetAsync(DavCredentials credentials, Uri calendar, string href, CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(credentials, new DavRequest("GET", Resolve(calendar, href)), cancellationToken).ConfigureAwait(false);
        if (response.Status is 404 or 410)
        {
            return null;
        }

        Check(response);
        return new RemoteObject(href, response.ETag, response.Body);
    }

    /// <summary>
    /// The events in <c>[from, to)</c>: series as their master with changed occurrences, as the server stores them.
    /// </summary>
    public async Task<IReadOnlyList<RemoteObject>> QueryAsync(DavCredentials credentials, Uri calendar, Instant from, Instant to, CancellationToken cancellationToken = default)
    {
        var body = new XElement(
            C + "calendar-query",
            Prop([D + "getetag", C + "calendar-data"]),
            new XElement(C + "filter", new XElement(
                C + "comp-filter",
                new XAttribute("name", "VCALENDAR"),
                new XElement(C + "comp-filter", new XAttribute("name", "VEVENT"), new XElement(C + "time-range", new XAttribute("start", IcsWriter.FormatUtc(from)), new XAttribute("end", IcsWriter.FormatUtc(to)))))));
        var response = await transport.SendAsync(credentials, new DavRequest("REPORT", calendar, Document(body), Depth: "1"), cancellationToken).ConfigureAwait(false);
        Check(response, 207);
        return Objects(response);
    }

    /// <returns>The new version if the server tells it; <c>Conflict</c> when the condition did not hold.</returns>
    public async Task<PutResult> PutAsync(DavCredentials credentials, Uri calendar, string href, string text, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(
            credentials,
            new DavRequest("PUT", Resolve(calendar, href), text, "text/calendar", IfMatch: ifMatch, IfNoneMatchAny: ifMatch is null),
            cancellationToken).ConfigureAwait(false);
        switch (response.Status)
        {
            case 412:
                return new PutResult(PutOutcome.Conflict);
            case 400 or 403 or 409 or 413 or 415 or 422:
                return new PutResult(PutOutcome.Refused); // this event, not the connection
            default:
                Check(response);
                return new PutResult(PutOutcome.Stored, response.ETag);
        }
    }

    /// <returns>False when the event changed meanwhile (<paramref name="ifMatch"/>) or the server refuses to delete it.</returns>
    public async Task<bool> DeleteAsync(DavCredentials credentials, Uri calendar, string href, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(credentials, new DavRequest("DELETE", Resolve(calendar, href), IfMatch: ifMatch), cancellationToken).ConfigureAwait(false);
        if (response.Status is 404 or 410)
        {
            return true;
        }

        if (response.Status is 403 or 409 or 412)
        {
            return false;
        }

        Check(response);
        return true;
    }

    /// <summary>The absolute address of a resource; servers may not send the password anywhere else with a foreign href.</summary>
    private static Uri Resolve(Uri calendar, string href) =>
        Uri.TryCreate(calendar, href, out var url) && DavUrl.MaySendCredentials(calendar, url)
            ? url
            : throw new RemoteCalendarUnreachableException(CalDavErrors.Redirect);

    private async Task<IReadOnlyList<RemoteCalendar>> DiscoverFromAsync(DavCredentials credentials, Uri start, CancellationToken cancellationToken)
    {
        // The address itself may be a calendar, a home (calendars one level below) or name the principal.
        var (url, items) = await PropFindAsync(credentials, start, "1", _calendarProperties, cancellationToken).ConfigureAwait(false);
        if (Calendars(url, items) is { Count: > 0 } direct)
        {
            return direct;
        }

        var self = items.FirstOrDefault(i => i.Href.TrimEnd('/') == url.AbsolutePath.TrimEnd('/')) ?? First(items);
        var home = Href(self, C + "calendar-home-set");
        if (home is null && Href(self, D + "current-user-principal") is { } principal)
        {
            (url, items) = await PropFindAsync(credentials, Resolve(url, principal), "0", [C + "calendar-home-set"], cancellationToken).ConfigureAwait(false);
            home = Href(First(items), C + "calendar-home-set");
        }

        if (home is null)
        {
            return [];
        }

        (url, items) = await PropFindAsync(credentials, Resolve(url, home), "1", _calendarProperties, cancellationToken).ConfigureAwait(false);
        return Calendars(url, items);
    }

    private static readonly XName[] _calendarProperties =
    [
        D + "resourcetype", D + "displayname", D + "current-user-principal", D + "current-user-privilege-set",
        C + "calendar-home-set", C + "supported-calendar-component-set", Apple + "calendar-color",
    ];

    private static List<RemoteCalendar> Calendars(Uri url, IReadOnlyList<Item> items)
    {
        var result = new List<RemoteCalendar>();
        foreach (var item in items)
        {
            var components = item.Properties.GetValueOrDefault(C + "supported-calendar-component-set")?.Elements(C + "comp").Select(c => c.Attribute("name")?.Value).ToList();
            if (item.Properties.GetValueOrDefault(D + "resourcetype")?.Element(C + "calendar") is null
                || (components is { Count: > 0 } && !components.Contains("VEVENT", StringComparer.OrdinalIgnoreCase))
                || !Uri.TryCreate(url, item.Href, out var address)
                || !DavUrl.MaySendCredentials(url, address))
            {
                continue;
            }

            var privileges = item.Properties.GetValueOrDefault(D + "current-user-privilege-set")?.Descendants(D + "privilege").Elements().Select(p => p.Name.LocalName).ToHashSet(StringComparer.Ordinal);
            var readOnly = privileges is { Count: > 0 } && !privileges.Overlaps(["all", "write", "write-content", "bind"]);
            var name = Text(item.Properties, D + "displayname") ?? Uri.UnescapeDataString(item.Href.TrimEnd('/').Split('/')[^1]);
            var color = Text(item.Properties, Apple + "calendar-color") is { Length: >= 7 } c && Core.Events.Event.IsValidColor(c[..7]) ? c[..7] : null;
            result.Add(new RemoteCalendar(address, name, color, readOnly));
        }

        return result;
    }

    private async Task<(Uri Url, IReadOnlyList<Item> Items)> PropFindAsync(DavCredentials credentials, Uri url, string depth, IReadOnlyList<XName> properties, CancellationToken cancellationToken)
    {
        var response = await transport.SendAsync(credentials, new DavRequest("PROPFIND", url, Document(new XElement(D + "propfind", Prop(properties))), Depth: depth), cancellationToken).ConfigureAwait(false);
        Check(response, 207);
        return (response.Url, Parse(response));
    }

    private static void Check(DavResponse response, int? expected = null)
    {
        if (expected is null ? response.IsSuccess : response.Status == expected)
        {
            return;
        }

        throw response.Status switch
        {
            401 => new RemoteCalendarAccessDeniedException(),
            402 or 403 => new RemoteCalendarAccessDeniedException(CalDavErrors.Forbidden),
            404 or 410 => new RemoteCalendarUnreachableException(CalDavErrors.CalendarGone),
            405 or (>= 200 and < 300) => new RemoteCalendarUnreachableException(CalDavErrors.NotCalDav),
            _ => new RemoteCalendarUnreachableException(CalDavErrors.HttpError),
        };
    }

    private static List<RemoteObject> Objects(DavResponse response) =>
        [.. Parse(response).Select(i => new RemoteObject(i.Href, Text(i.Properties, D + "getetag"), i.Properties.GetValueOrDefault(C + "calendar-data")?.Value)).Where(o => !string.IsNullOrWhiteSpace(o.Text))];

    /// <summary>One <c>response</c>: the path and the properties that were found.</summary>
    private sealed record Item(string Href, IReadOnlyDictionary<XName, XElement> Properties);

    private static Item? First(IReadOnlyList<Item> items) => items.Count > 0 ? items[0] : null;

    private static List<Item> Parse(DavResponse response)
    {
        XElement? root;
        try
        {
            using var text = new StringReader(response.Body);
            using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false });
            root = XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.NotCalDav);
        }

        if (root?.Name != D + "multistatus")
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.NotCalDav);
        }

        var items = new List<Item>();
        foreach (var element in root.Elements(D + "response"))
        {
            if (element.Element(D + "href")?.Value.Trim() is not { Length: > 0 } href || !Uri.TryCreate(response.Url, href, out var url))
            {
                continue;
            }

            var properties = new Dictionary<XName, XElement>();
            foreach (var property in element.Elements(D + "propstat")
                .Where(p => p.Element(D + "status")?.Value is not { } status || status.Contains(" 200", StringComparison.Ordinal))
                .Elements(D + "prop").Elements())
            {
                properties[property.Name] = property;
            }

            // On the same host the path identifies the resource, however the server writes it.
            var sameHost = string.Equals(url.Authority, response.Url.Authority, StringComparison.OrdinalIgnoreCase);
            items.Add(new Item(sameHost ? url.PathAndQuery : url.AbsoluteUri, properties));
        }

        return items;
    }

    private static string? Text(IReadOnlyDictionary<XName, XElement>? properties, XName name) =>
        properties?.GetValueOrDefault(name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static string? Href(Item? item, XName name) =>
        item?.Properties.GetValueOrDefault(name)?.Element(D + "href")?.Value.Trim() is { Length: > 0 } value ? value : null;

    private static XElement Prop(IEnumerable<XName> names) => new(D + "prop", names.Select(n => new XElement(n)));

    private static string Document(XElement root)
    {
        root.SetAttributeValue(XNamespace.Xmlns + "d", D.NamespaceName);
        root.SetAttributeValue(XNamespace.Xmlns + "c", C.NamespaceName);
        return new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n").Append(root.ToString(SaveOptions.DisableFormatting)).ToString();
    }
}

public enum PutOutcome
{
    Stored,

    /// <summary>The event exists already, or changed meanwhile.</summary>
    Conflict,

    /// <summary>The server does not accept this event.</summary>
    Refused,
}

public sealed record PutResult(PutOutcome Outcome, string? ETag = null);
