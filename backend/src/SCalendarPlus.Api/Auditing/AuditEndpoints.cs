using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;

namespace SCalendarPlus.Api.Auditing;

/// <param name="Kind"><c>user</c>, <c>anonymous</c> or <c>system</c>.</param>
/// <param name="Name">Null for the system and for deleted accounts.</param>
public sealed record HistoryActorResponse(string Kind, Guid? UserId, string? Name);

/// <param name="Field">What changed, e.g. <c>title</c> or <c>times.start</c>.</param>
/// <param name="Before">Null: was not set.</param>
/// <param name="After">Null: is not set any more. Equal to <c>before</c>: whom or what the change is about (person, occurrence).</param>
public sealed record HistoryChangeResponse(string Field, string? Before, string? After);

/// <param name="Action">e.g. <c>event.updated</c>, <c>calendar.grant.created</c>, <c>group.member.role_changed</c>.</param>
/// <param name="ResourceType"><c>calendar</c>, <c>event</c> or <c>group</c>; the history of a calendar includes its events.</param>
/// <param name="Title">Name of the event, calendar or group.</param>
/// <param name="Changes">Empty for creations and deletions.</param>
public sealed record HistoryEntryResponse(
    Guid Id,
    DateTimeOffset At,
    string Action,
    HistoryActorResponse Actor,
    string ResourceType,
    string ResourceId,
    string? Title,
    IReadOnlyList<HistoryChangeResponse> Changes)
{
    public static HistoryEntryResponse From(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var row = entry.Entry;
        return new(
            row.Id,
            row.At.ToDateTimeOffset(),
            row.Action,
            new HistoryActorResponse(row.ActorKind, row.ActorUserId, entry.ActorName),
            row.ResourceType,
            row.ResourceId,
            entry.Title,
            [.. entry.Changes.Select(c => new HistoryChangeResponse(c.Field, c.Before, c.After))]);
    }
}

/// <param name="Names">Names of the users and groups whose ids occur in <c>changes</c>.</param>
/// <param name="Plan">The plan of the resource's owner.</param>
/// <param name="HistoryDays">How far back this plan shows the history; null = unlimited.</param>
/// <param name="CanUpgrade">It is the caller's own plan.</param>
public sealed record HistoryResponse(
    IReadOnlyList<HistoryEntryResponse> Items,
    string? NextCursor,
    IReadOnlyDictionary<Guid, string> Names,
    string Plan,
    int? HistoryDays,
    bool CanUpgrade);

/// <summary><c>GET /api/v1/audit</c>: who changed what (<see cref="AuditHistoryService"/>).</summary>
internal static class AuditEndpoints
{
    public const string Tag = "Audit";

    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/audit", GetAsync).WithTags(Tag).WithName("GetHistory")
            .WithSummary("History of a calendar, event or group")
            .WithDescription("resourceType: calendar (level manage; includes its events, deleted ones too), event (event level manage; since its last move to another calendar) or group (admins and owners). Newest first. Entries older than historyDays of the owner's plan are not returned.");
        return v1;
    }

    private static async Task<Ok<HistoryResponse>> GetAsync(
        string resourceType,
        Guid resourceId,
        int? limit,
        string? cursor,
        ClaimsPrincipal principal,
        AuditHistoryService history,
        CancellationToken cancellationToken)
    {
        var result = await history.GetAsync(principal.UserId(), resourceType, resourceId, PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new HistoryResponse(
            [.. result.Entries.Items.Select(HistoryEntryResponse.From)],
            result.Entries.NextCursor,
            result.Names,
            EntitlementErrors.PlanName(result.Plan.Plan),
            result.Plan.Limits.HistoryDays,
            result.BilledToActor));
    }
}
