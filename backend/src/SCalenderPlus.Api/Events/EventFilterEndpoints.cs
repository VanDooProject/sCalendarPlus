using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Core.Users;

namespace SCalenderPlus.Api.Events;

/// <summary>
/// <c>GET/PUT /me/event-filter</c>: my category filter, stored per account (<see cref="EventFilterService"/>).
/// <c>PUT</c> requires <c>If-Match</c> with the filter's ETag or <c>*</c>.
/// </summary>
internal static class EventFilterEndpoints
{
    private const string ETagSource = "GET /api/v1/me/event-filter";

    public static RouteGroupBuilder MapEventFilterEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/me/event-filter", GetAsync).WithTags(EventEndpoints.Tag).WithName("GetMyEventFilter").RequireScope(ApiScopes.EventsRead)
            .WithSummary("My category filter (with ETag)")
            .WithDescription("Clients show only events with one of these categories (ignoring case); empty: no filter. GET /events is not filtered.");
        v1.MapPut("/me/event-filter", PutAsync).WithTags(EventEndpoints.Tag).WithName("PutMyEventFilter").RequireScope(ApiScopes.EventsWrite)
            .WithSummary("Replace my category filter (requires If-Match)")
            .WithDescription("At most 50 names of up to 50 characters; an empty list removes the filter. If-Match: the ETag of GET /me/event-filter (or *).");
        return v1;
    }

    private static async Task<Ok<EventFilterResponse>> GetAsync(ClaimsPrincipal principal, EventFilterService filters, HttpResponse response, CancellationToken cancellationToken) =>
        Respond(await filters.GetAsync(principal.UserId(), cancellationToken).ConfigureAwait(false), response);

    private static async Task<Ok<EventFilterResponse>> PutAsync(
        PutEventFilterRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        EventFilterService filters,
        HttpResponse response,
        CancellationToken cancellationToken) =>
        Respond(
            await filters.PutAsync(
                principal.UserId(),
                request.Categories!,
                current => ETags.Require(ifMatch, ETags.Of(current), ETagSource),
                cancellationToken).ConfigureAwait(false),
            response);

    private static Ok<EventFilterResponse> Respond(IReadOnlyList<string> categories, HttpResponse response)
    {
        var body = new EventFilterResponse(categories, ETags.Of(categories));
        response.Headers.ETag = body.Etag;
        return TypedResults.Ok(body);
    }
}

/// <param name="Categories">Show only events with one of these categories; empty: no filter.</param>
/// <param name="Etag">The <c>If-Match</c> of <c>PUT /me/event-filter</c>.</param>
public sealed record EventFilterResponse(IReadOnlyList<string> Categories, string Etag);

public sealed class PutEventFilterRequest
{
    [Required]
    public IReadOnlyList<string>? Categories { get; init; }
}
