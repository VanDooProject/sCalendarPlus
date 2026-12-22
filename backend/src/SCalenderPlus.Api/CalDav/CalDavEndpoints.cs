using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Errors;
using static SCalenderPlus.Api.CalDav.DavXml;

namespace SCalenderPlus.Api.CalDav;

/// <summary>
/// The CalDAV server (ical-caldav.md §3): the subset of RFC 4918, 4791 and 6578 that calendar apps use, on top of
/// <see cref="CalDavService"/>. <c>/.well-known/caldav</c> leads to <c>/dav/</c>, which names the user's principal,
/// whose <c>calendar-home-set</c> lists the calendars. Errors have the WebDAV form (<c>DAV:error</c> with the
/// precondition), with the reason as <c>responsedescription</c>. Not part of the OpenAPI document: HTTP methods and
/// bodies are not expressible there.
/// </summary>
internal static class CalDavEndpoints
{
    private const string Capabilities = "1, 3, access-control, calendar-access";
    private const string CalendarContentType = "text/calendar; charset=utf-8";

    private static readonly string[] _methods = ["OPTIONS", "PROPFIND", "PROPPATCH", "REPORT", "GET", "HEAD", "PUT", "DELETE", "MOVE", "MKCALENDAR", "MKCOL", "COPY", "LOCK", "UNLOCK", "ACL", "POST"];

    private static readonly InstantPattern _utc = InstantPattern.CreateWithInvariantCulture("uuuuMMdd'T'HHmmss'Z'");

    /// <summary>The path below <c>/dav</c>, checked against the signed-in user (other users' paths do not exist).</summary>
    private enum Kind
    {
        Unknown,
        Root,
        Principal,
        Home,
        Calendar,
        Object,
    }

    private sealed record Target(Kind Kind, string CalendarId = "", string Name = "");

    public static IEndpointRouteBuilder MapCalDavEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Any method: clients send their first PROPFIND here (RFC 6764 §5).
        endpoints.Map("/.well-known/caldav", (HttpContext context) =>
        {
            context.Response.StatusCode = StatusCodes.Status301MovedPermanently;
            context.Response.Headers.Location = CalDavPaths.Root;
        }).AllowAnonymous().ExcludeFromDescription().RequireRateLimiting(RateLimitingSetup.CalDav);

        endpoints.MapMethods("/dav/{**path}", _methods, HandleAsync)
            .RequireAuthorization(CalDavAuthenticationHandler.Policy)
            .RequireRateLimiting(RateLimitingSetup.CalDav)
            .DisableCsrfProtection()
            .ExcludeFromDescription();
        return endpoints;
    }

    private static async Task HandleAsync(HttpContext context, CalDavService dav)
    {
        var userId = context.User.UserId();
        var target = Parse(context.Request.Path.Value ?? string.Empty, userId);
        context.Response.Headers["DAV"] = Capabilities;
        try
        {
            await (context.Request.Method switch
            {
                "OPTIONS" => OptionsAsync(context, target),
                "PROPFIND" => PropFindAsync(context, dav, userId, target),
                "PROPPATCH" => PropPatchAsync(context, target),
                "REPORT" => ReportAsync(context, dav, userId, target),
                "GET" or "HEAD" => GetAsync(context, dav, userId, target),
                "PUT" => PutAsync(context, dav, userId, target),
                "DELETE" => DeleteAsync(context, dav, userId, target),
                "MOVE" => MoveAsync(context, dav, userId, target),
                _ => MethodNotAllowedAsync(context, target),
            }).ConfigureAwait(false);
        }
        catch (XmlException)
        {
            await ErrorAsync(context, StatusCodes.Status400BadRequest, null, "The request is not well-formed XML.").ConfigureAwait(false);
        }
        catch (AppException ex)
        {
            var (status, precondition) = Map(ex);
            await ErrorAsync(context, status, precondition, ex.Detail).ConfigureAwait(false);
        }
    }

    /// <summary>The WebDAV status and precondition element of an expected failure.</summary>
    private static (int Status, XElement? Precondition) Map(AppException error) => error.Code switch
    {
        ErrorCodes.InsufficientPermission or ErrorCodes.CalendarFrozen or ErrorCodes.FeatureNotInPlan => (StatusCodes.Status403Forbidden, new XElement(D + "need-privileges")),
        ErrorCodes.UidConflict => (StatusCodes.Status403Forbidden, new XElement(C + "no-uid-conflict")),
        ErrorCodes.IcsInvalid or ErrorCodes.IcsTooComplex or ErrorCodes.RecurrenceInvalid or ErrorCodes.RecurrenceNotSupported or ErrorCodes.ValidationFailed =>
            (StatusCodes.Status403Forbidden, new XElement(C + "valid-calendar-object-resource")),
        _ => (ProblemCatalogue.Entries[error.Code].Status, null),
    };

    private static Task ErrorAsync(HttpContext context, int status, XElement? precondition, string? detail)
    {
        var error = new XElement(D + "error", precondition);
        if (detail is not null)
        {
            error.Add(new XElement(D + "responsedescription", Clean(detail)));
        }

        return WriteAsync(context.Response, status, error, context.RequestAborted);
    }

    private static Task NotFoundAsync(HttpContext context) => ErrorAsync(context, StatusCodes.Status404NotFound, null, "Not found.");

    private static Target Parse(string path, Guid userId)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool Mine(string segment) => Guid.TryParse(segment, out var id) && id == userId;
        return segments switch
        {
            ["dav"] => new Target(Kind.Root),
            ["dav", "principals", var user] when Mine(user) => new Target(Kind.Principal),
            ["dav", "calendars", var user] when Mine(user) => new Target(Kind.Home),
            ["dav", "calendars", var user, var calendar] when Mine(user) => new Target(Kind.Calendar, calendar),
            ["dav", "calendars", var user, var calendar, var name] when Mine(user) => new Target(Kind.Object, calendar, name),
            _ => new Target(Kind.Unknown),
        };
    }

    /// <summary>A path or absolute URL a client sent (href, Destination), decoded; null when it is not below <c>/dav</c>.</summary>
    private static Target? ParseHref(string? href, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        var text = href.Trim();
        var path = Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri!.AbsolutePath : text;
        return Parse(string.Join('/', path.Split('/').Select(Uri.UnescapeDataString)), userId) is { Kind: not Kind.Unknown } target ? target : null;
    }

    private static string AllowedMethods(Target target) => target.Kind switch
    {
        Kind.Object => "OPTIONS, GET, HEAD, PUT, DELETE, MOVE, PROPFIND, PROPPATCH",
        Kind.Calendar => "OPTIONS, PROPFIND, PROPPATCH, REPORT",
        _ => "OPTIONS, PROPFIND, PROPPATCH",
    };

    private static Task OptionsAsync(HttpContext context, Target target)
    {
        context.Response.Headers.Allow = AllowedMethods(target);
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentLength = 0;
        return Task.CompletedTask;
    }

    private static Task MethodNotAllowedAsync(HttpContext context, Target target)
    {
        context.Response.Headers.Allow = AllowedMethods(target);
        return ErrorAsync(context, StatusCodes.Status405MethodNotAllowed, null, "Not supported. Create and configure calendars in the web app.");
    }

    private static async Task PropFindAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        var ct = context.RequestAborted;
        var body = await ReadAsync(context.Request, ct).ConfigureAwait(false);
        var requested = body?.Element(D + "prop")?.Elements().Select(e => e.Name).Distinct().ToList();
        var namesOnly = body?.Element(D + "propname") is not null;
        var children = context.Request.Headers["Depth"].ToString().Trim() != "0"; // infinity: one level, like 1
        var responses = new List<XElement>();
        void Add(string href, IReadOnlyDictionary<XName, Func<XElement>> properties) => responses.Add(CalDavProperties.Response(href, properties, requested, namesOnly));
        switch (target.Kind)
        {
            case Kind.Root:
                Add(CalDavPaths.Root, CalDavProperties.OfRoot(userId));
                break;
            case Kind.Principal when await dav.UserAsync(userId, ct).ConfigureAwait(false) is { } user:
                Add(CalDavPaths.Principal(userId), CalDavProperties.OfPrincipal(user));
                break;
            case Kind.Home:
                Add(CalDavPaths.Home(userId), CalDavProperties.OfHome(userId));
                if (children)
                {
                    foreach (var calendar in await dav.CollectionsAsync(userId, ct).ConfigureAwait(false))
                    {
                        Add(CalDavPaths.Calendar(userId, calendar.Id), CalDavProperties.OfCalendar(userId, calendar));
                    }
                }

                break;
            case Kind.Calendar when await dav.FindCollectionAsync(userId, target.CalendarId, ct).ConfigureAwait(false) is { } calendar:
                Add(CalDavPaths.Calendar(userId, calendar.Id), CalDavProperties.OfCalendar(userId, calendar));
                if (children)
                {
                    foreach (var item in await dav.ObjectsAsync(userId, calendar, cancellationToken: ct).ConfigureAwait(false))
                    {
                        Add(CalDavPaths.Object(userId, calendar.Id, item.Name), CalDavProperties.OfObject(userId, item));
                    }
                }

                break;
            case Kind.Object when await FindObjectAsync(dav, userId, target, ct).ConfigureAwait(false) is { } item:
                Add(CalDavPaths.Object(userId, target.CalendarId, item.Name), CalDavProperties.OfObject(userId, item));
                break;
            default:
                await NotFoundAsync(context).ConfigureAwait(false);
                return;
        }

        await MultiStatusAsync(context, responses).ConfigureAwait(false);
    }

    /// <summary>Names, colors and order are managed in the web app: every property is refused, which clients accept silently.</summary>
    private static async Task PropPatchAsync(HttpContext context, Target target)
    {
        if (target.Kind == Kind.Unknown)
        {
            await NotFoundAsync(context).ConfigureAwait(false);
            return;
        }

        var body = await ReadAsync(context.Request, context.RequestAborted).ConfigureAwait(false);
        var names = body?.Elements().Elements(D + "prop").Elements().Select(e => new XElement(e.Name)).ToList() ?? [];
        await MultiStatusAsync(
            context,
            [new XElement(D + "response", Href(context.Request.Path.ToUriComponent()), new XElement(D + "propstat", new XElement(D + "prop", names), Status(StatusCodes.Status403Forbidden)))]).ConfigureAwait(false);
    }

    private static async Task ReportAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        var ct = context.RequestAborted;
        var report = await ReadAsync(context.Request, ct).ConfigureAwait(false);
        var supported = report is not null && (report.Name == C + "calendar-query" || report.Name == C + "calendar-multiget" || report.Name == D + "sync-collection");
        if (!supported || target.Kind != Kind.Calendar)
        {
            await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(D + "supported-report"), "This report is not supported here.").ConfigureAwait(false);
            return;
        }

        if (await dav.FindCollectionAsync(userId, target.CalendarId, ct).ConfigureAwait(false) is not { } calendar)
        {
            await NotFoundAsync(context).ConfigureAwait(false);
            return;
        }

        var requested = report!.Element(D + "prop")?.Elements().Select(e => e.Name).Distinct().ToList();
        XElement Response(CalDavObject item) => CalDavProperties.Response(CalDavPaths.Object(userId, calendar.Id, item.Name), CalDavProperties.OfObject(userId, item), requested);
        static XElement Gone(string href) => new(D + "response", Href(href), Status(StatusCodes.Status404NotFound));

        if (report.Name == C + "calendar-multiget")
        {
            var hrefs = report.Elements(D + "href").Select(h => h.Value.Trim()).Distinct(StringComparer.Ordinal)
                .Select(h => (Href: h, Target: ParseHref(h, userId)))
                .ToList();
            var names = hrefs.Where(h => h.Target is { Kind: Kind.Object } t && t.CalendarId == target.CalendarId).ToList();
            var found = (await dav.FindObjectsAsync(userId, calendar, [.. names.Select(h => h.Target!.Name)], ct).ConfigureAwait(false)).ToLookup(o => o.Name, StringComparer.Ordinal);
            await MultiStatusAsync(context, hrefs.Select(h =>
                h.Target is { Kind: Kind.Object } t && t.CalendarId == target.CalendarId && found[t.Name].FirstOrDefault() is { } item
                    ? CalDavProperties.Response(h.Href, CalDavProperties.OfObject(userId, item), requested)
                    : Gone(h.Href))).ConfigureAwait(false);
            return;
        }

        if (report.Name == D + "sync-collection")
        {
            if (calendar.SyncToken is null)
            {
                await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(D + "supported-report"), "\"Shared with me\" has no change log.").ConfigureAwait(false);
                return;
            }

            if (await dav.ChangesAsync(userId, calendar, report.Element(D + "sync-token")?.Value.Trim(), ct).ConfigureAwait(false) is not { } changes)
            {
                await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(D + "valid-sync-token"), "Start over with an empty sync token.").ConfigureAwait(false);
                return;
            }

            if (int.TryParse(report.Element(D + "limit")?.Element(D + "nresults")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
                && changes.Changed.Count + changes.Removed.Count > limit)
            {
                await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(D + "number-of-matches-within-limits"), "Partial results are not supported.").ConfigureAwait(false);
                return;
            }

            await MultiStatusAsync(
                context,
                [
                    .. changes.Changed.Select(Response),
                    .. changes.Removed.Select(name => Gone(CalDavPaths.Object(userId, calendar.Id, name))),
                    new XElement(D + "sync-token", changes.SyncToken),
                ]).ConfigureAwait(false);
            return;
        }

        if (!TryReadFilter(report, out var filter))
        {
            await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(C + "supported-filter"), "Only filters by VEVENT, time range and UID are supported.").ConfigureAwait(false);
            return;
        }

        var items = filter.Nothing ? [] : await dav.ObjectsAsync(userId, calendar, filter.From, filter.To, ct).ConfigureAwait(false);
        await MultiStatusAsync(context, items.Where(filter.Matches).Select(Response)).ConfigureAwait(false);
    }

    /// <param name="Nothing">Asks for components we do not have (VTODO, VJOURNAL).</param>
    private sealed record Filter(bool Nothing, Instant? From, Instant? To, string? Uid)
    {
        public bool Matches(CalDavObject item) =>
            Uid is null || string.Equals(item.View.Event.Uid, Uid, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Core.Events.Event.NativeUid(item.View.Event.Id), Uid, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadFilter(XElement report, out Filter filter)
    {
        filter = new Filter(false, null, null, null);
        if (report.Element(C + "filter")?.Element(C + "comp-filter") is not { } calendar)
        {
            return true;
        }

        if (calendar.Elements().Any(e => e.Name != C + "comp-filter"))
        {
            return false;
        }

        if (calendar.Element(C + "comp-filter") is not { } component)
        {
            return true;
        }

        if (component.Attribute("name")?.Value != "VEVENT")
        {
            filter = filter with { Nothing = true };
            return true;
        }

        foreach (var condition in component.Elements())
        {
            if (condition.Name == C + "time-range")
            {
                var (start, end) = (condition.Attribute("start")?.Value, condition.Attribute("end")?.Value);
                var (from, to) = (start is null ? null : _utc.Parse(start), end is null ? null : _utc.Parse(end));
                if (from is { Success: false } || to is { Success: false })
                {
                    return false;
                }

                filter = filter with { From = from?.Value, To = to?.Value };
            }
            else if (condition.Name == C + "prop-filter" && condition.Attribute("name")?.Value == "UID"
                && condition.Element(C + "text-match") is { } match && match.Attribute("negate-condition")?.Value != "yes")
            {
                filter = filter with { Uid = match.Value };
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static async Task GetAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        if (target.Kind != Kind.Object)
        {
            await (target.Kind == Kind.Unknown ? NotFoundAsync(context) : MethodNotAllowedAsync(context, target)).ConfigureAwait(false);
            return;
        }

        if (await FindObjectAsync(dav, userId, target, context.RequestAborted).ConfigureAwait(false) is not { } item)
        {
            await NotFoundAsync(context).ConfigureAwait(false);
            return;
        }

        var response = context.Response;
        response.Headers.ETag = item.ETag;
        response.Headers.CacheControl = "private, no-cache";
        if (context.Request.Headers.IfNoneMatch.ToString().Split(',', StringSplitOptions.TrimEntries).Contains(item.ETag))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        var body = Encoding.UTF8.GetBytes(item.Text);
        response.ContentType = CalendarContentType;
        response.ContentLength = body.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static async Task PutAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        if (target.Kind != Kind.Object)
        {
            await MethodNotAllowedAsync(context, target).ConfigureAwait(false);
            return;
        }

        if (await ReadBodyAsync(context).ConfigureAwait(false) is not { } text)
        {
            await ErrorAsync(context, StatusCodes.Status403Forbidden, new XElement(C + "max-resource-size"), "The event is too large.").ConfigureAwait(false);
            return;
        }

        // No ETag in the answer: what is stored is not byte for byte what was sent, so clients must fetch it (RFC 4791 §5.3.4).
        var created = await dav.PutAsync(userId, target.CalendarId, target.Name, text, Conditions(context.Request), context.RequestAborted).ConfigureAwait(false);
        context.Response.StatusCode = created ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
    }

    private static async Task DeleteAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        if (target.Kind != Kind.Object)
        {
            await MethodNotAllowedAsync(context, target).ConfigureAwait(false); // calendars are deleted in the web app only
            return;
        }

        await dav.DeleteAsync(userId, target.CalendarId, target.Name, Conditions(context.Request), context.RequestAborted).ConfigureAwait(false);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static async Task MoveAsync(HttpContext context, CalDavService dav, Guid userId, Target target)
    {
        if (target.Kind != Kind.Object || ParseHref(context.Request.Headers["Destination"], userId) is not { Kind: Kind.Object } destination)
        {
            await ErrorAsync(context, StatusCodes.Status403Forbidden, null, "Only events can be moved, to another calendar.").ConfigureAwait(false);
            return;
        }

        await dav.MoveAsync(userId, target.CalendarId, target.Name, destination.CalendarId, destination.Name, Conditions(context.Request), context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers.Location = CalDavPaths.Object(userId, destination.CalendarId, destination.Name);
        context.Response.StatusCode = StatusCodes.Status201Created;
    }

    private static async Task<CalDavObject?> FindObjectAsync(CalDavService dav, Guid userId, Target target, CancellationToken cancellationToken) =>
        await dav.FindCollectionAsync(userId, target.CalendarId, cancellationToken).ConfigureAwait(false) is { } calendar
            ? (await dav.FindObjectsAsync(userId, calendar, [target.Name], cancellationToken).ConfigureAwait(false)).SingleOrDefault()
            : null;

    private static CalDavConditions Conditions(HttpRequest request) =>
        new(request.Headers.IfMatch.ToString() is { Length: > 0 } match ? match : null, request.Headers.IfNoneMatch.ToString().Trim() == "*");

    private static async Task<string?> ReadBodyAsync(HttpContext context)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > CalDavService.MaxResourceSize)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), context.RequestAborted).ConfigureAwait(false);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\uFEFF');
    }

    private static Task MultiStatusAsync(HttpContext context, IEnumerable<XElement> responses) =>
        WriteAsync(context.Response, StatusCodes.Status207MultiStatus, new XElement(D + "multistatus", responses), context.RequestAborted);
}
