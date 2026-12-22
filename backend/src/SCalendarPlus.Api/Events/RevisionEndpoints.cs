using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.Events;

namespace SCalendarPlus.Api.Events;

/// <summary>A version of an event's content.</summary>
/// <param name="Revision">Number of the version, from 1.</param>
/// <param name="ChangedBy">Who made it; absent when unknown or not a person.</param>
/// <param name="RestoredFrom">The version this one restored.</param>
public sealed record EventRevisionResponse(
    int Revision,
    DateTimeOffset CreatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EventCreatorResponse? ChangedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RestoredFrom,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CoverTitle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Location,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
    string Status,
    string Transparency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color,
    IReadOnlyList<string> Categories,
    EventTimeResponse Start,
    EventTimeResponse End,
    bool AllDay,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EventRecurrenceResponse? Recurrence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<EventExceptionResponse>? Exceptions)
{
    public static EventRevisionResponse From(EventRevisionView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var (row, content) = (view.Revision, view.Content);
        var (start, end) = EventTimeResponse.From(content.Times);
        return new EventRevisionResponse(
            row.Revision,
            row.CreatedAt.ToDateTimeOffset(),
            row.ActorUserId is { } actor ? new EventCreatorResponse(actor, view.ActorName) : null,
            row.RestoredFrom,
            content.Title,
            content.CoverTitle,
            content.Description,
            content.Location,
            content.Url,
            EventResponse.Format(content.Status),
            EventResponse.Format(content.Transparency),
            content.Color,
            [.. content.Categories],
            start,
            end,
            content.AllDay,
            EventRecurrenceResponse.From(content),
            EventExceptionResponse.From(content, busy: false));
    }
}

/// <param name="Deleted">The event is deleted; restoring a version brings it back.</param>
/// <param name="Items">Newest first, at most 100; empty when the event never changed.</param>
public sealed record EventRevisionsResponse(bool Deleted, IReadOnlyList<EventRevisionResponse> Items);

/// <summary><c>/api/v1/events/{id}/revisions</c> (roadmap M8), see <see cref="EventRevisionService"/>.</summary>
internal static class RevisionEndpoints
{
    public static void MapRevisionEndpoints(this RouteGroupBuilder events)
    {
        events.MapGet("/{id:guid}/revisions", ListAsync).WithName("ListEventRevisions")
            .WithSummary("Earlier versions of an event, newest first (edit; also for deleted events)")
            .WithDescription("The content after each change, the newest being the current one: details, times, recurrence and exceptions, not permissions or the calendar. Empty when the event never changed. Up to 100 are kept. Below edit: 403; no level: 404. ETag: of the event, for the If-Match of a restore (also when it is deleted).");
        events.MapPost("/{id:guid}/revisions/{revision:int}/restore", RestoreAsync).WithName("RestoreEventRevision")
            .WithSummary("Restore a version of an event, or bring back a deleted one (edit; requires If-Match)")
            .WithDescription("The version's content becomes the event's, as a new revision; permissions and calendar stay. A series split by \"this and following\" keeps the series split off, so occurrences may appear twice. Free plan of the calendar's owner: 402 feature_not_in_plan (feature event_restore). Frozen calendar: 409. Deleted event whose UID is in use again: 409 uid_conflict. If-Match: the ETag of GET /events/{id} or of the revisions (or *); stale: 412.");
    }

    private static async Task<Ok<EventRevisionsResponse>> ListAsync(Guid id, ClaimsPrincipal principal, EventRevisionService revisions, HttpResponse response, CancellationToken cancellationToken)
    {
        var result = await revisions.ListAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        response.Headers.ETag = EventResponse.From(result.Current).HeaderETag();
        return TypedResults.Ok(new EventRevisionsResponse(result.Current.Event.IsDeleted, [.. result.Items.Select(EventRevisionResponse.From)]));
    }

    private static async Task<Ok<EventResponse>> RestoreAsync(
        Guid id,
        int revision,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        EventRevisionService revisions,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await revisions.RestoreAsync(
            principal.UserId(),
            id,
            revision,
            current => ETags.Require(ifMatch, EventResponse.From(current).HeaderETag(), "GET /api/v1/events/{id}/revisions"),
            cancellationToken).ConfigureAwait(false);
        var body = EventResponse.From(view);
        response.Headers.ETag = body.HeaderETag();
        return TypedResults.Ok(body);
    }
}
