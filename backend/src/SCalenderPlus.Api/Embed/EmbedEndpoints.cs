using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using SCalenderPlus.Api.Events;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Api.Embed;

/// <summary>
/// The public endpoints of the calendar widget (api.md "Embedded calendars", <see cref="EmbeddedCalendarService"/>).
/// The secret of a share link made for a website is the credential; it travels in the header
/// <see cref="TokenHeader"/>, never in a URL, so it does not reach access logs or traces.
/// </summary>
internal static class EmbedEndpoints
{
    public const string TokenHeader = "X-Share-Token";
    public const string Tag = "Embed";

    /// <summary>Longest window: two months (the widget shows one, with the days around it).</summary>
    private const int MaxDays = 62;

    public static RouteGroupBuilder MapEmbedEndpoints(this RouteGroupBuilder v1)
    {
        var embed = v1.MapGroup("/embed/calendar").WithTags(Tag).AllowAnonymous();
        embed.MapGet(string.Empty, GetAsync).WithName("GetEmbeddedCalendar").RequireRateLimiting(RateLimitingSetup.EmbedRead)
            .WithSummary("The calendar behind a website link (X-Share-Token)")
            .WithDescription("Name, color and time zone for the widget. poweredBy: the widget names the product (Free plan of the calendar's owner). Unknown, revoked and expired links, and share links not created with embed: 404.");
        embed.MapGet("/events", EventsAsync).WithName("ListEmbeddedEvents").RequireRateLimiting(RateLimitingSetup.EmbedRead)
            .WithSummary("Events behind a website link in a window (X-Share-Token)")
            .WithDescription("Occurrences overlapping [from, to) (at most 62 days), ordered by start, as the anonymous principal sees them with the link's level as ceiling: with free_busy, or when an event restricts link holders to it, title is null and no details are sent; hidden events never appear. No creators, permissions or other internals.");
        embed.MapPost("/report", ReportAsync).WithName("ReportEmbeddedCalendar").RequireRateLimiting(RateLimitingSetup.AbuseReport)
            .WithSummary("Report an embedded calendar to the operator (X-Share-Token)")
            .WithDescription("reason: spam, phishing, illegal or other. The calendar's managers are not told. 5 per hour per client IP.");
        return v1;
    }

    private static async Task<Ok<EmbeddedCalendarResponse>> GetAsync(
        [FromHeader(Name = TokenHeader)] string? token,
        EmbeddedCalendarService embedded,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var found = await embedded.GetAsync(token, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new EmbeddedCalendarResponse(
            found.Calendar.Name, found.Calendar.Color, found.Calendar.DefaultTimeZone, PermissionLevels.Format(found.Level), found.PoweredBy));
    }

    private static async Task<Ok<EmbeddedEventsResponse>> EventsAsync(
        [FromHeader(Name = TokenHeader)] string? token,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? timeZone,
        EmbeddedCalendarService embedded,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var query = EventWindows.Parse(from, to, null, timeZone, EventWindows.Occurrences);
        if (query.To - query.From > Duration.FromDays(MaxDays))
        {
            throw Validation.Failed("to", $"A window spans at most {MaxDays} days.");
        }

        var window = await embedded.WindowAsync(token, query, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new EmbeddedEventsResponse([.. window.Items.Select(EmbeddedEventResponse.From)], window.Truncated));
    }

    private static async Task<NoContent> ReportAsync(
        [FromHeader(Name = TokenHeader)] string? token,
        ReportCalendarRequest request,
        EmbeddedCalendarService embedded,
        CancellationToken cancellationToken)
    {
        var reason = request.Reason switch
        {
            "spam" => AbuseReason.Spam,
            "phishing" => AbuseReason.Phishing,
            "illegal" => AbuseReason.Illegal,
            "other" => AbuseReason.Other,
            _ => throw Validation.Failed("reason", "Use spam, phishing, illegal or other."),
        };
        await embedded.ReportAsync(token, reason, request.Message, request.ContactEmail, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

/// <param name="Color"><c>#rrggbb</c>.</param>
/// <param name="TimeZone">IANA id of the calendar's default time zone.</param>
/// <param name="Level">The link's level: <c>free_busy</c> or <c>read</c>.</param>
/// <param name="PoweredBy">Show "Powered by" (Free plan).</param>
public sealed record EmbeddedCalendarResponse(string Name, string Color, string TimeZone, string Level, bool PoweredBy);

/// <param name="Truncated">More events matched than were returned.</param>
public sealed record EmbeddedEventsResponse(IReadOnlyList<EmbeddedEventResponse> Items, bool Truncated);

/// <summary>An event or occurrence as visitors of a website see it.</summary>
/// <param name="Id">Unique in the window: the event's id, for occurrences <c>{id}:{recurrenceId}</c>.</param>
/// <param name="Title">Null = busy: only the times are public.</param>
/// <param name="Status"><c>confirmed</c>, <c>tentative</c> or <c>cancelled</c>; null when busy.</param>
/// <param name="Color"><c>#rrggbb</c>; null = the calendar's color.</param>
public sealed record EmbeddedEventResponse(
    string Id,
    string? Title,
    string? Description,
    string? Location,
    string? Url,
    string? Status,
    string? Color,
    EventTimeResponse Start,
    EventTimeResponse End,
    bool AllDay)
{
    public static EmbeddedEventResponse From(EventView view)
    {
        // Through the app's representation, so the busy projection has one definition.
        var seen = EventResponse.From(view);
        return new EmbeddedEventResponse(
            seen.OccurrenceId ?? seen.Id.ToString(), seen.Title, seen.Description, seen.Location, seen.Url, seen.Status, seen.Color, seen.Start, seen.End, seen.AllDay);
    }
}

public sealed class ReportCalendarRequest
{
    /// <summary><c>spam</c>, <c>phishing</c>, <c>illegal</c> or <c>other</c>.</summary>
    [Required]
    public string Reason { get; init; } = string.Empty;

    [StringLength(AbuseReport.MessageMaxLength)]
    public string? Message { get; init; }

    /// <summary>Where the operator may ask back (optional).</summary>
    [EmailAddress]
    [StringLength(AbuseReport.ContactEmailMaxLength)]
    public string? ContactEmail { get; init; }
}
