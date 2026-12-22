using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Core.Events;

namespace SCalenderPlus.Api.Events;

/// <summary>Someone invited to an event.</summary>
/// <param name="Optional">Their participation is optional.</param>
/// <param name="Status"><c>needs_action</c> (no answer yet), <c>accepted</c>, <c>declined</c> or <c>tentative</c>.</param>
/// <param name="RespondedAt">When they last answered; absent without an answer.</param>
public sealed record AttendeeResponse(
    Guid UserId,
    string DisplayName,
    bool Optional,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RespondedAt)
{
    public static AttendeeResponse From(AttendeeView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var attendee = view.Attendee;
        return new(attendee.UserId, view.DisplayName, attendee.Optional, Format(attendee.Status), attendee.RespondedAt?.ToDateTimeOffset());
    }

    private static string Format(AttendeeStatus status) => status switch
    {
        AttendeeStatus.Accepted => "accepted",
        AttendeeStatus.Declined => "declined",
        AttendeeStatus.Tentative => "tentative",
        _ => "needs_action",
    };
}

/// <summary>The attendees of an event, by name.</summary>
public sealed record EventAttendeesResponse(Guid EventId, IReadOnlyList<AttendeeResponse> Items)
{
    public static EventAttendeesResponse From(Guid eventId, IReadOnlyList<AttendeeView> attendees) =>
        new(eventId, [.. attendees.Select(AttendeeResponse.From)]);
}

public sealed class InviteAttendeesRequest
{
    /// <summary>1–200 user ids; people who are invited already are left as they are.</summary>
    [Required]
    public IReadOnlyList<Guid>? UserIds { get; init; }

    /// <summary>Invite them as optional participants.</summary>
    public bool Optional { get; init; }

    public IReadOnlyList<Guid> Parse() =>
        UserIds is { Count: > 0 and <= EventAttendee.MaxPerEvent } ids
            ? ids
            : throw Validation.Failed("userIds", $"Give 1 to {EventAttendee.MaxPerEvent} user ids.");
}

public sealed class RsvpRequest
{
    /// <summary><c>accepted</c>, <c>declined</c> or <c>tentative</c>.</summary>
    [Required]
    public string Response { get; init; } = string.Empty;

    public AttendeeStatus Parse() => Response switch
    {
        "accepted" => AttendeeStatus.Accepted,
        "declined" => AttendeeStatus.Declined,
        "tentative" => AttendeeStatus.Tentative,
        _ => throw Validation.Failed("response", "Use accepted, declined or tentative."),
    };
}
