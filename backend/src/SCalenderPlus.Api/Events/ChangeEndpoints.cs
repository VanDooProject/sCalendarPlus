using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;

namespace SCalenderPlus.Api.Events;

/// <summary>One changed event.</summary>
/// <param name="Change"><c>upsert</c>: add or replace it with <c>event</c>; <c>delete</c>: remove it (deleted, or the caller lost access).</param>
/// <param name="Event">The event or series master as the caller sees it now, with <c>etag</c>; absent for <c>delete</c>.</param>
public sealed record EventChangeResponse(
    Guid Id,
    string Change,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EventResponse? Event);

/// <param name="NextToken">The <c>since</c> of the next request. Keep it only after the items are applied.</param>
/// <param name="HasMore">More changes are waiting: ask again right away.</param>
public sealed record EventChangesResponse(IReadOnlyList<EventChangeResponse> Items, string NextToken, bool HasMore);

/// <summary><c>/api/v1/changes</c> (roadmap M8, api.md §4 "Changes"): incremental sync, see <see cref="EventChangeFeed"/>.</summary>
internal static class ChangeEndpoints
{
    public static void MapChangeEndpoints(this RouteGroupBuilder v1) =>
        v1.MapGet("/changes", SinceAsync).WithTags(EventEndpoints.Tag).WithName("ListEventChanges")
            .WithSummary("Events that changed since a token, as I see them (incremental sync)")
            .WithDescription("Start without since: the answer has no items, only nextToken; then load the events with GET /events. Later pass that token as since: each event of my calendars (or only calendarIds) and shared with me that changed is listed once in its current state, as upsert with the event (series: the master) or as delete when it is gone or I can no longer see it. An event may be listed again without a visible difference (compare etag). Changes appear once all earlier transactions are finished, normally at once. 410 sync_token_invalid: my access to a calendar or group changed, an event was shared with me from a calendar I don't see, the token is older than 90 days, or calendarIds differ; start again without since. limit: log entries per answer, 1 to 1000 (default 500).");

    private static async Task<Ok<EventChangesResponse>> SinceAsync(
        [FromQuery] string? since,
        [FromQuery] Guid[]? calendarIds,
        [FromQuery] int? limit,
        ClaimsPrincipal principal,
        EventChangeFeed feed,
        CancellationToken cancellationToken)
    {
        if (calendarIds is { Length: > EventWindows.MaxCalendarIds })
        {
            throw Validation.Failed("calendarIds", $"At most {EventWindows.MaxCalendarIds} calendars per query.");
        }

        var set = await feed.SinceAsync(
            principal.UserId(),
            string.IsNullOrEmpty(since) ? null : since,
            calendarIds is { Length: > 0 } ? calendarIds : null,
            limit ?? EventChangeFeed.DefaultLimit,
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new EventChangesResponse(
            [.. set.Items.Select(c => new EventChangeResponse(c.EventId, c.View is null ? "delete" : "upsert", c.View is null ? null : EventResponse.From(c.View).WithEtag()))],
            set.NextToken,
            set.HasMore));
    }
}
