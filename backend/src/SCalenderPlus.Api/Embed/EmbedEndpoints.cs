using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using SCalenderPlus.Api.Bookings;
using SCalenderPlus.Api.Events;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Core.Bookings;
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
            .WithDescription("Occurrences overlapping [from, to) (at most 62 days), ordered by start, as the anonymous principal sees them with the link's level as ceiling: with free_busy, or when an event restricts link holders to it, title is null and no details are sent; hidden events never appear. registration: visitors can register for the coming event on a booking page. No creators, permissions or other internals.");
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
        RegistrationService registrations,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var query = EventWindows.Parse(from, to, null, timeZone, EventWindows.Occurrences);
        if (query.To - query.From > Duration.FromDays(MaxDays))
        {
            throw Validation.Failed("to", $"A window spans at most {MaxDays} days.");
        }

        var window = await embedded.WindowAsync(token, query, cancellationToken).ConfigureAwait(false);
        var open = await registrations.OfWindowAsync(window.Items, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new EmbeddedEventsResponse([.. window.Items.Select(v => EmbeddedEventResponse.From(v, open))], window.Truncated));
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
/// <param name="Registration">Null: visitors cannot register for it (no booking page, over, or too far ahead).</param>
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
    bool AllDay,
    EmbeddedRegistrationResponse? Registration)
{
    internal static EmbeddedEventResponse From(EventView view, IReadOnlyDictionary<string, (BookingPage Page, RegistrationDate Date)> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);

        // Through the app's representation, so the busy projection has one definition.
        var seen = EventResponse.From(view);
        var id = seen.OccurrenceId ?? seen.Id.ToString();
        var registration = registrations.TryGetValue(id, out var found) ? EmbeddedRegistrationResponse.From(found.Page, found.Date) : null;
        return new EmbeddedEventResponse(
            id, seen.Title, seen.Description, seen.Location, seen.Url, seen.Status, seen.Color, seen.Start, seen.End, seen.AllDay, registration);
    }
}

/// <summary>Registration for an event of the widget; the event's id is the page's <c>date</c>.</summary>
/// <param name="Slug">The booking page: <c>/book/{slug}?date={id}</c>, in websites <c>/embed/book/{slug}?date={id}</c>.</param>
/// <param name="State"><c>open</c>, <c>waitlist</c> (full, but the waiting list is open), <c>full</c> or <c>closed</c>.</param>
/// <param name="SeatsLeft">Null = unlimited.</param>
/// <param name="RequiresApproval">The host confirms every registration.</param>
public sealed record EmbeddedRegistrationResponse(string Slug, string State, int? SeatsLeft, bool RequiresApproval)
{
    internal static EmbeddedRegistrationResponse From(BookingPage page, RegistrationDate date) =>
        new(page.Slug, BookingInput.Snake(date.State), PublicBookingDatesResponse.SeatsLeft(date), page.RequiresApproval);
}
