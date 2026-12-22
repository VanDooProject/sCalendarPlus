using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Notifications;

namespace SCalendarPlus.Api.Notifications;

/// <summary><c>/api/v1/notifications</c>: the caller's notifications in the app (<see cref="NotificationService"/>).</summary>
internal static class NotificationListEndpoints
{
    public static RouteGroupBuilder MapNotificationListEndpoints(this RouteGroupBuilder v1)
    {
        var notifications = v1.MapGroup("/notifications").WithTags(NotificationEndpoints.Tag);
        notifications.MapGet("", ListAsync).WithName("ListNotifications")
            .WithSummary("My notifications, newest first")
            .WithDescription("Kept for 90 days. Those about an event I can no longer read are left out, so a page can be shorter than its limit although nextCursor is set.");
        notifications.MapPost("/read", ReadAsync).WithName("MarkNotificationsRead")
            .WithSummary("Mark notifications as read (idempotent)")
            .WithDescription("Either ids, or upTo: that notification and all older ones.");
        return v1;
    }

    private static async Task<Ok<NotificationListResponse>> ListAsync(int? limit, string? cursor, ClaimsPrincipal principal, NotificationService notifications, CancellationToken cancellationToken)
    {
        var list = await notifications.ListAsync(principal.UserId(), PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new NotificationListResponse(
            [.. list.Page.Items.Select(n => new NotificationResponse(n.Id, n.Type, n.Title, n.Text, n.Link, n.CreatedAt.ToDateTimeOffset(), n.ReadAt is not null))],
            list.Page.NextCursor,
            list.Unread));
    }

    private static async Task<NoContent> ReadAsync(MarkNotificationsReadRequest request, ClaimsPrincipal principal, NotificationService notifications, CancellationToken cancellationToken)
    {
        await (request switch
        {
            { Ids: { } ids, UpTo: null } => notifications.MarkReadAsync(principal.UserId(), ids, cancellationToken),
            { Ids: null, UpTo: { } newest } => notifications.MarkReadUpToAsync(principal.UserId(), newest, cancellationToken),
            _ => throw Validation.Failed("ids", "Use either ids or upTo."),
        }).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

/// <param name="Unread">All unread ones, not only of this page; at most 100 are counted.</param>
public sealed record NotificationListResponse(IReadOnlyList<NotificationResponse> Items, string? NextCursor, int Unread);

/// <param name="Type">e.g. <c>event_reminder</c>.</param>
/// <param name="Text">Lines separated by <c>\n</c>, in the language I had when it was sent.</param>
/// <param name="Link">Path in the web app.</param>
public sealed record NotificationResponse(Guid Id, string Type, string Title, string Text, string? Link, DateTimeOffset CreatedAt, bool Read);

public sealed class MarkNotificationsReadRequest
{
    [MaxLength(PageRequest.MaxLimit)]
    public IReadOnlyList<Guid>? Ids { get; init; }

    public Guid? UpTo { get; init; }
}
