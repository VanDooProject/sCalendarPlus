using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Notifications;

/// <param name="Unread">Unread ones the user may see, counted up to <see cref="NotificationService.MaxUnread"/>.</param>
public sealed record NotificationList(Page<Notification> Page, int Unread);

/// <summary>
/// The user's notifications in the app. Those about an event are left out while the user cannot read the event
/// (access revoked, event deleted): the text names it.
/// </summary>
public sealed class NotificationService(IAppDbContext db, EventQueryService events, IClock clock)
{
    public const int MaxUnread = 100;

    /// <summary>Newest first. A page can be shorter than its limit although more follow (<c>NextCursor</c>).</summary>
    public async Task<NotificationList> ListAsync(Guid userId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var mine = db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderByDescending(n => n.Id);
        var rows = page.After is { } after ? mine.Where(n => n.Id.CompareTo(after) < 0) : mine;
        var found = page.ToPage(await rows.Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false), n => n.Id);
        var unread = await mine.Where(n => n.ReadAt == null).Take(MaxUnread).ToListAsync(cancellationToken).ConfigureAwait(false);

        var levels = await events.LevelsAsync(userId, [.. found.Items.Concat(unread).Select(n => n.EventId).OfType<Guid>().Distinct()], cancellationToken).ConfigureAwait(false);
        bool Visible(Notification n) => n.EventId is not { } id || levels.GetValueOrDefault(id) >= EventLevel.Read;
        return new NotificationList(found with { Items = [.. found.Items.Where(Visible)] }, unread.Count(Visible));
    }

    /// <summary>Marks the listed notifications as read; ids of other users are ignored (idempotent).</summary>
    public Task MarkReadAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        MarkReadAsync(db.Notifications.Where(n => n.UserId == userId && ids.Contains(n.Id)), cancellationToken);

    /// <summary>Marks a notification and all older ones as read, so one that arrives meanwhile stays unread.</summary>
    public Task MarkReadUpToAsync(Guid userId, Guid newest, CancellationToken cancellationToken = default) =>
        MarkReadAsync(db.Notifications.Where(n => n.UserId == userId && n.Id.CompareTo(newest) <= 0), cancellationToken);

    /// <summary>Deletes notifications older than <see cref="Notification.Retention"/> (worker).</summary>
    public Task<int> TrimAsync(CancellationToken cancellationToken = default)
    {
        var limit = clock.Now() - Notification.Retention;
        return db.Notifications.Where(n => n.CreatedAt < limit).ExecuteDeleteAsync(cancellationToken);
    }

    private Task<int> MarkReadAsync(IQueryable<Notification> rows, CancellationToken cancellationToken)
    {
        var now = clock.Now();
        return rows.Where(n => n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
    }
}
