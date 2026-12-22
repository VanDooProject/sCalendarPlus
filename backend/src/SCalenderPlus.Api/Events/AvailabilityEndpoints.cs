using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Api.Events;

/// <summary>A person (<c>user</c>) or a <c>group</c>.</summary>
public sealed record AvailabilityPrincipalDto([property: Required] string Type, Guid Id);

/// <summary>Whose busy times, and when.</summary>
public sealed class AvailabilityRequest
{
    /// <summary>1 to 200 people or groups.</summary>
    [Required]
    public IReadOnlyList<AvailabilityPrincipalDto>? Principals { get; init; }

    /// <summary>Window start (RFC 3339 instant).</summary>
    [Required]
    public DateTimeOffset? From { get; init; }

    /// <summary>Window end (exclusive), at most 43 days after <c>from</c>.</summary>
    [Required]
    public DateTimeOffset? To { get; init; }

    /// <summary>IANA zone that places all-day events; default UTC.</summary>
    public string? TimeZone { get; init; }
}

public sealed record BusyBlockResponse(DateTimeOffset Start, DateTimeOffset End);

/// <param name="Known">False: I see none of their calendars, so they may be busy or not.</param>
/// <param name="Busy">Merged busy times within the window, in order.</param>
public sealed record PrincipalAvailabilityResponse(AvailabilityPrincipalDto Principal, bool Known, IReadOnlyList<BusyBlockResponse> Busy);

/// <param name="Truncated">Too many events: busy times may be missing; ask for a smaller window.</param>
public sealed record AvailabilityResponse(IReadOnlyList<PrincipalAvailabilityResponse> Items, bool Truncated);

/// <summary><c>/api/v1/availability</c> (roadmap M8), see <see cref="AvailabilityService"/>.</summary>
internal static class AvailabilityEndpoints
{
    public static void MapAvailabilityEndpoints(this RouteGroupBuilder v1) =>
        v1.MapPost("/availability", GetAsync).WithTags(EventEndpoints.Tag).WithName("GetAvailability")
            .WithSummary("When people and groups are busy, as far as I may see it")
            .WithDescription("Busy times from the calendars each person or group owns, from events I see at least as free_busy; transparent events don't count. Only times, no event data. Group calendars count for the group, not for its members. known: false means that I see none of their calendars (the same for ids that don't exist).");

    private static async Task<Ok<AvailabilityResponse>> GetAsync(AvailabilityRequest request, ClaimsPrincipal principal, AvailabilityService availability, CancellationToken cancellationToken)
    {
        var window = EventWindows.Parse(request.From, request.To, null, request.TimeZone);
        var result = await availability.GetAsync(
            principal.UserId(),
            [.. request.Principals!.Select(Parse)],
            window.From,
            window.To,
            window.ViewerZone ?? NodaTime.DateTimeZone.Utc,
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new AvailabilityResponse(
            [.. result.Items.Select(i => new PrincipalAvailabilityResponse(
                new AvailabilityPrincipalDto(PrincipalTypes.Format(i.Principal.Type), i.Principal.Id),
                i.Known,
                [.. i.Busy.Select(b => new BusyBlockResponse(b.Start.ToDateTimeOffset(), b.End.ToDateTimeOffset()))]))],
            result.Truncated));
    }

    private static AvailabilityPrincipal Parse(AvailabilityPrincipalDto principal) => principal?.Type switch
    {
        "user" => new(PrincipalType.User, principal.Id),
        "group" => new(PrincipalType.Group, principal.Id),
        _ => throw Validation.Failed("principals", "Use { type: user | group, id }."),
    };
}
