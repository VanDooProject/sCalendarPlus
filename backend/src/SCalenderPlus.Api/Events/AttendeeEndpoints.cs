using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Events;

namespace SCalenderPlus.Api.Events;

/// <summary><c>/api/v1/events/{id}/attendees</c> and <c>/rsvp</c>: internal invitations. Rules live in <see cref="EventAttendeeService"/>.</summary>
internal static class AttendeeEndpoints
{
    public static RouteGroupBuilder MapAttendeeEndpoints(this RouteGroupBuilder events)
    {
        events.MapGet("/{id:guid}/attendees", ListAsync).WithName("ListEventAttendees")
            .WithSummary("Who is invited and how they answered (event level read)");
        events.MapPost("/{id:guid}/attendees", InviteAsync).WithName("InviteEventAttendees")
            .WithSummary("Invite users to the event (event level edit)")
            .WithDescription("For the whole event (a series: all occurrences). People who cannot read the event get a user → read override with the invitation, which needs event level manage (else 403 insufficient_permission, also for unknown ids) and follows the rules of PUT /events/{id}/overrides: 422 override_invalid (not selectable), 403 external_sharing_not_allowed, 402 plan_limit_reached. Frozen calendars: 409 calendar_frozen. Needs a verified email.")
            .RequireVerifiedEmail();
        events.MapDelete("/{id:guid}/attendees/{userId:guid}", RemoveAsync).WithName("RemoveEventAttendee")
            .WithSummary("Withdraw an invitation (event level edit), or remove myself")
            .WithDescription("Read access that came with the invitation ends when the caller has event level manage; otherwise it stays until someone who may change the event's permissions removes it.");
        events.MapPost("/{id:guid}/rsvp", RespondAsync).WithName("RespondToEvent")
            .WithSummary("Answer my invitation: accepted, declined or tentative")
            .WithDescription("For the whole event (a series: all occurrences); can be changed any time. Not invited: 404.");
        return events;
    }

    private static async Task<Ok<EventAttendeesResponse>> ListAsync(Guid id, ClaimsPrincipal principal, EventAttendeeService attendees, CancellationToken cancellationToken) =>
        TypedResults.Ok(EventAttendeesResponse.From(id, await attendees.ListAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<EventAttendeesResponse>> InviteAsync(Guid id, InviteAttendeesRequest request, ClaimsPrincipal principal, EventAttendeeService attendees, CancellationToken cancellationToken) =>
        TypedResults.Ok(EventAttendeesResponse.From(id, await attendees.InviteAsync(principal.UserId(), id, request.Parse(), request.Optional, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> RemoveAsync(Guid id, Guid userId, ClaimsPrincipal principal, EventAttendeeService attendees, CancellationToken cancellationToken)
    {
        await attendees.RemoveAsync(principal.UserId(), id, userId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<EventAttendeesResponse>> RespondAsync(Guid id, RsvpRequest request, ClaimsPrincipal principal, EventAttendeeService attendees, CancellationToken cancellationToken) =>
        TypedResults.Ok(EventAttendeesResponse.From(id, await attendees.RespondAsync(principal.UserId(), id, request.Parse(), cancellationToken).ConfigureAwait(false)));
}
