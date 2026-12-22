using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Notifications;

/// <summary>The app's own list (<see cref="NotificationService"/>): always on, so everybody is reached without any setup. Digests are left out: they name many events, whose access could not be checked again when the list is read.</summary>
internal sealed class InAppNotificationChannel(IAppDbContext db, IClock clock) : INotificationChannel
{
    public Task QueueAsync(
        IReadOnlyCollection<UserSummary> users,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject,
        CancellationToken cancellationToken)
    {
        foreach (var user in type == NotificationType.Digest ? [] : users)
        {
            var content = render(user);
            db.Notifications.Add(new Notification
            {
                UserId = user.Id,
                Type = NotificationTypes.Format(type),
                EventId = subject?.EventId,
                Title = Cut(content.Subject, Notification.TitleMaxLength),
                Text = Cut(string.Join('\n', content.Paragraphs), Notification.TextMaxLength),
                Link = content.Action?.Url.PathAndQuery,
                CreatedAt = clock.Now(),
            });
        }

        return Task.CompletedTask;
    }

    private static string Cut(string value, int length) => value.Length <= length ? value : string.Concat(value.AsSpan(0, length - 1), "…");
}
