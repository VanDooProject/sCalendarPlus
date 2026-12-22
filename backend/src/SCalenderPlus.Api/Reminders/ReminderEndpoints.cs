using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Reminders;

namespace SCalenderPlus.Api.Reminders;

/// <summary>My reminders of an event.</summary>
/// <param name="MinutesBefore">Ascending; see the request.</param>
public sealed record EventRemindersResponse(Guid EventId, IReadOnlyList<int> MinutesBefore);

public sealed class ReplaceRemindersRequest
{
    /// <summary>
    /// At most 5 values, 0 to 40320 (4 weeks) before the start; empty removes all. All-day events count from midnight in
    /// my time zone and also take −1439 to −1: 900 is 09:00 the day before, −540 is 09:00 on the day.
    /// </summary>
    [Required]
    public IReadOnlyList<int> MinutesBefore { get; init; } = [];
}

/// <summary><c>/api/v1/events/{id}/reminders</c>: the caller's own reminders. Rules live in <see cref="ReminderService"/>.</summary>
internal static class ReminderEndpoints
{
    public static RouteGroupBuilder MapReminderEndpoints(this RouteGroupBuilder events)
    {
        events.MapGet("/{id:guid}/reminders", GetAsync).WithName("GetEventReminders")
            .WithSummary("My reminders of the event (event level read)");
        events.MapPut("/{id:guid}/reminders", ReplaceAsync).WithName("ReplaceEventReminders")
            .WithSummary("Replace my reminders of the event (event level read)")
            .WithDescription("Only for me, for every occurrence of a series. My notification settings decide where reminders arrive. Nothing is sent once I can no longer read the event.");
        return events;
    }

    private static async Task<Ok<EventRemindersResponse>> GetAsync(Guid id, ClaimsPrincipal principal, ReminderService reminders, CancellationToken cancellationToken) =>
        TypedResults.Ok(new EventRemindersResponse(id, await reminders.GetAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<EventRemindersResponse>> ReplaceAsync(Guid id, ReplaceRemindersRequest request, ClaimsPrincipal principal, ReminderService reminders, CancellationToken cancellationToken) =>
        TypedResults.Ok(new EventRemindersResponse(id, await reminders.ReplaceAsync(principal.UserId(), id, request.MinutesBefore, cancellationToken).ConfigureAwait(false)));
}
