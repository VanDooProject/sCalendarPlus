using System.Xml.Linq;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Users;
using static SCalenderPlus.Api.CalDav.DavXml;

namespace SCalenderPlus.Api.CalDav;

/// <summary>Paths below <c>/dav</c> (ical-caldav.md §3.2).</summary>
internal static class CalDavPaths
{
    public const string Root = "/dav/";

    public static string Principal(Guid userId) => $"{Root}principals/{userId}/";

    public static string Home(Guid userId) => $"{Root}calendars/{userId}/";

    public static string Calendar(Guid userId, string calendarId) => $"{Home(userId)}{calendarId}/";

    public static string Object(Guid userId, string calendarId, string name) => Calendar(userId, calendarId) + Uri.EscapeDataString(name);
}

/// <summary>The live properties of every kind of resource. Values are created on demand; a missing name is a 404 propstat.</summary>
internal static class CalDavProperties
{
    private static readonly XName[] _expensive = [C + "calendar-data", D + "sync-token", C + "calendar-timezone", D + "supported-report-set"];

    public static Dictionary<XName, Func<XElement>> OfRoot(Guid userId) => new()
    {
        [D + "resourcetype"] = () => new XElement(D + "resourcetype", new XElement(D + "collection")),
        [D + "current-user-principal"] = () => new XElement(D + "current-user-principal", Href(CalDavPaths.Principal(userId))),
        [D + "principal-collection-set"] = () => new XElement(D + "principal-collection-set", Href(CalDavPaths.Root + "principals/")),
        [C + "calendar-home-set"] = () => new XElement(C + "calendar-home-set", Href(CalDavPaths.Home(userId))),
    };

    public static Dictionary<XName, Func<XElement>> OfPrincipal(UserSummary user)
    {
        var result = OfRoot(user.Id);
        result[D + "resourcetype"] = () => new XElement(D + "resourcetype", new XElement(D + "principal"));
        result[D + "displayname"] = () => new XElement(D + "displayname", Clean(user.DisplayName));
        result[D + "principal-URL"] = () => new XElement(D + "principal-URL", Href(CalDavPaths.Principal(user.Id)));
        result[C + "calendar-user-address-set"] = () => new XElement(
            C + "calendar-user-address-set",
            Href("mailto:" + user.Email),
            Href(CalDavPaths.Principal(user.Id)));
        result[CS + "email-address-set"] = () => new XElement(CS + "email-address-set", new XElement(CS + "email-address", user.Email));
        return result;
    }

    public static Dictionary<XName, Func<XElement>> OfHome(Guid userId)
    {
        var result = OfRoot(userId);
        result[D + "owner"] = () => new XElement(D + "owner", Href(CalDavPaths.Principal(userId)));
        result[D + "current-user-privilege-set"] = () => Privileges("read");
        return result;
    }

    public static Dictionary<XName, Func<XElement>> OfCalendar(Guid userId, CalDavCalendar calendar)
    {
        var result = new Dictionary<XName, Func<XElement>>
        {
            [D + "resourcetype"] = () => new XElement(D + "resourcetype", new XElement(D + "collection"), new XElement(C + "calendar")),
            [D + "displayname"] = () => new XElement(D + "displayname", Clean(calendar.Name)),
            [D + "owner"] = () => new XElement(D + "owner", Href(CalDavPaths.Principal(userId))),
            [D + "current-user-principal"] = () => new XElement(D + "current-user-principal", Href(CalDavPaths.Principal(userId))),
            [D + "current-user-privilege-set"] = () => CalendarPrivileges(calendar),
            [D + "supported-report-set"] = () => Reports(calendar),
            [CS + "getctag"] = () => new XElement(CS + "getctag", calendar.CTag),
            [D + "getetag"] = () => new XElement(D + "getetag", $"\"{calendar.CTag}\""),
            [Apple + "calendar-color"] = () => new XElement(Apple + "calendar-color", calendar.Color + "ff"),
            [C + "supported-calendar-component-set"] = () => new XElement(C + "supported-calendar-component-set", new XElement(C + "comp", new XAttribute("name", "VEVENT"))),
            [C + "supported-calendar-data"] = () => new XElement(
                C + "supported-calendar-data",
                new XElement(C + "calendar-data", new XAttribute("content-type", "text/calendar"), new XAttribute("version", "2.0"))),
            [C + "max-resource-size"] = () => new XElement(C + "max-resource-size", CalDavService.MaxResourceSize),
            [C + "calendar-timezone"] = () => new XElement(C + "calendar-timezone", TimeZoneObject(calendar.TimeZone)),
        };
        if (!string.IsNullOrEmpty(calendar.Description))
        {
            result[C + "calendar-description"] = () => new XElement(C + "calendar-description", Clean(calendar.Description));
        }

        if (calendar.SyncToken is { } token)
        {
            result[D + "sync-token"] = () => new XElement(D + "sync-token", token);
        }

        return result;
    }

    public static Dictionary<XName, Func<XElement>> OfObject(Guid userId, CalDavObject item) => new()
    {
        [D + "resourcetype"] = () => new XElement(D + "resourcetype"),
        [D + "getetag"] = () => new XElement(D + "getetag", item.ETag),
        [D + "getcontenttype"] = () => new XElement(D + "getcontenttype", "text/calendar; charset=utf-8; component=vevent"),
        [D + "getcontentlength"] = () => new XElement(D + "getcontentlength", System.Text.Encoding.UTF8.GetByteCount(item.Text)),
        [D + "getlastmodified"] = () => new XElement(D + "getlastmodified", LastModified(item)),
        [D + "owner"] = () => new XElement(D + "owner", Href(CalDavPaths.Principal(userId))),
        [D + "current-user-principal"] = () => new XElement(D + "current-user-principal", Href(CalDavPaths.Principal(userId))),
        [D + "current-user-privilege-set"] = () => item.CanEdit ? Privileges("read", "write-content", "unbind") : Privileges("read"),
        [C + "calendar-data"] = () => new XElement(C + "calendar-data", Clean(item.Text)),
    };

    /// <summary>
    /// One <c>response</c> of a multistatus. <paramref name="requested"/> null = <c>allprop</c>, which leaves out the
    /// properties RFC 4791 and 6578 exclude from it.
    /// </summary>
    public static XElement Response(string href, IReadOnlyDictionary<XName, Func<XElement>> properties, IReadOnlyList<XName>? requested, bool namesOnly = false)
    {
        var names = requested ?? [.. properties.Keys.Except(_expensive)];
        var found = new XElement(D + "prop", names.Where(properties.ContainsKey).Select(n => namesOnly ? new XElement(n) : properties[n]()));
        var missing = new XElement(D + "prop", names.Where(n => !properties.ContainsKey(n)).Select(n => new XElement(n)));
        var response = new XElement(D + "response", Href(href));
        if (found.HasElements || !missing.HasElements)
        {
            response.Add(new XElement(D + "propstat", found, Status(StatusCodes.Status200OK)));
        }

        if (missing.HasElements)
        {
            response.Add(new XElement(D + "propstat", missing, Status(StatusCodes.Status404NotFound)));
        }

        return response;
    }

    /// <summary>When the event changed — for busy-only viewers its creation: later edits of hidden fields must not show.</summary>
    private static string LastModified(CalDavObject item) =>
        (Core.Events.EventVisibility.IsBusyOnly(item.View.Level) ? item.View.Event.CreatedAt : item.View.Event.UpdatedAt)
            .ToDateTimeOffset().ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Clients only have "writable" and "read-only" calendars. Whoever may add events gets a writable one; events of
    /// others they may not edit say so themselves and are refused.
    /// </summary>
    private static XElement CalendarPrivileges(CalDavCalendar calendar) =>
        calendar.CanEdit ? Privileges("read", "write", "write-content", "bind", "unbind")
        : calendar.CanAdd ? Privileges("read", "write-content", "bind", "unbind")
        : Privileges("read");

    private static XElement Privileges(params string[] names) => new(
        D + "current-user-privilege-set",
        names.Append("read-current-user-privilege-set").Select(n => new XElement(D + "privilege", new XElement(D + n))));

    private static XElement Reports(CalDavCalendar calendar)
    {
        List<XName> reports = [C + "calendar-query", C + "calendar-multiget"];
        if (calendar.SyncToken is not null)
        {
            reports.Add(D + "sync-collection");
        }

        return new XElement(D + "supported-report-set", reports.Select(r => new XElement(D + "supported-report", new XElement(D + "report", new XElement(r)))));
    }

    private static string TimeZoneObject(string zoneId)
    {
        var writer = new IcsWriter();
        writer.Begin("VCALENDAR").Raw("VERSION", "2.0").Raw("PRODID", FeedRenderer.ProductId);
        var now = NodaTime.SystemClock.Instance.GetCurrentInstant();
        VTimeZoneBuilder.Write(writer, NodaTime.DateTimeZoneProviders.Tzdb.GetZoneOrNull(zoneId) ?? NodaTime.DateTimeZone.Utc, now, now);
        return writer.End("VCALENDAR").ToString();
    }
}
