using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Notifications;

/// <summary>What a notification is about, for channels that re-check access when it is read.</summary>
public sealed record NotificationSubject(Guid? CalendarId = null, Guid? EventId = null);

/// <summary>
/// Notifies accounts on every <see cref="INotificationChannel"/>. Stages the messages in the current unit of work, so
/// nothing is sent unless the caller's <c>SaveChangesAsync</c> succeeds. The caller decides who may know: check
/// access before calling. Suspended accounts get nothing.
/// </summary>
public interface IUserNotifier
{
    /// <param name="render">The content for one user, in their <see cref="UserSummary.Locale"/>; shared by all channels, so don't mention "this email".</param>
    Task QueueAsync(
        IReadOnlyCollection<Guid> userIds,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// One way to reach users (email, Telegram, …). A channel decides itself which of the users it reaches: address or
/// chat known, instance configured, type not turned off. It gets all recipients at once, so it can load their
/// settings in one query and send once to a shared address. What leaves the app goes through
/// <see cref="EmailTemplate.OutsideApp"/>.
/// </summary>
public interface INotificationChannel
{
    /// <summary>Stages the messages in the current unit of work; never saves or sends itself.</summary>
    Task QueueAsync(
        IReadOnlyCollection<UserSummary> users,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject,
        CancellationToken cancellationToken);
}

internal sealed class UserNotifier(IUserDirectory users, IEnumerable<INotificationChannel> channels) : IUserNotifier
{
    public async Task QueueAsync(
        IReadOnlyCollection<Guid> userIds,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(render);

        var recipients = (await users.GetAsync(userIds, cancellationToken).ConfigureAwait(false)).Values.Where(u => !u.Inactive).ToList();
        if (recipients.Count == 0)
        {
            return;
        }

        foreach (var channel in channels)
        {
            await channel.QueueAsync(recipients, type, render, subject, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Email to confirmed addresses, unless the user turned the type off; the outbox drops everything on instances
/// without email.
/// </summary>
internal sealed class EmailNotificationChannel(IAppDbContext db, IEmailOutbox outbox) : INotificationChannel
{
    /// <summary>Group invites have their own email, which also goes to addresses without an account (<c>GroupInviteService</c>).</summary>
    public static bool Covers(NotificationType type) => type != NotificationType.GroupInvite;

    public async Task QueueAsync(
        IReadOnlyCollection<UserSummary> users,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject,
        CancellationToken cancellationToken)
    {
        if (!Covers(type))
        {
            return;
        }

        var ids = users.Where(u => u.EmailVerified).Select(u => u.Id).ToList();
        var preferences = await db.NotificationPreferences.AsNoTracking()
            .Where(p => ids.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, cancellationToken).ConfigureAwait(false);
        foreach (var user in users.Where(u => u.EmailVerified && (!preferences.TryGetValue(u.Id, out var p) || p.WantsEmail(type))))
        {
            outbox.Queue(render(user).OutsideApp(ReminderNotice.IsGerman(user)).Render(user.Email, user.DisplayName));
        }
    }
}
