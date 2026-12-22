using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Notifications;

/// <param name="Email">Null: not optional, this type has its own email (<see cref="EmailNotificationChannel"/>).</param>
public sealed record NotificationTypeSetting(NotificationType Type, TelegramMode Telegram, bool? Email);

/// <summary>A change of one type; null members stay as they are.</summary>
public sealed record NotificationTypeChange(NotificationType Type, TelegramMode? Telegram, bool? Email);

public sealed record NotificationSettings(TelegramStatus Telegram, IReadOnlyList<NotificationTypeSetting> Types);

/// <summary>Which notification types reach the user by email and in Telegram. The list in the app always gets everything.</summary>
public sealed class NotificationSettingsService(IAppDbContext db, TelegramLinkService telegram, IClock clock)
{
    public async Task<NotificationSettings> GetAsync(Guid userId, CancellationToken cancellationToken = default) => ViewOf(
        await db.TelegramLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false),
        await db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken).ConfigureAwait(false));

    /// <summary>Changes the listed types; the others keep their setting.</summary>
    /// <param name="precondition">Checks If-Match against the current settings; throws to refuse.</param>
    public Task<NotificationSettings> UpdateAsync(
        Guid userId,
        IReadOnlyCollection<NotificationTypeChange> changes,
        Action<NotificationSettings>? precondition = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Any(c => c.Email is not null && !EmailNotificationChannel.Covers(c.Type)))
        {
            throw Validation.Failed("types", "The email of this type cannot be turned off.");
        }

        return telegram.ChangeAsync(
            userId,
            async (link, ct) =>
            {
                var preferences = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId, ct).ConfigureAwait(false);
                precondition?.Invoke(ViewOf(link, preferences));
                foreach (var change in changes)
                {
                    if (change.Telegram is { } mode)
                    {
                        link.SetMode(change.Type, mode);
                    }

                    if (change.Email is { } wanted)
                    {
                        if (preferences is null)
                        {
                            preferences = new NotificationPreferences { UserId = userId };
                            db.NotificationPreferences.Add(preferences);
                        }

                        preferences.SetEmail(change.Type, wanted);
                        preferences.UpdatedAt = clock.Now();
                    }
                }

                return ViewOf(link, preferences);
            },
            cancellationToken);
    }

    private NotificationSettings ViewOf(TelegramLink? link, NotificationPreferences? preferences) => new(
        telegram.StatusOf(link),
        [.. NotificationTypes.All.Select(t => new NotificationTypeSetting(
            t,
            link?.ModeOf(t) ?? TelegramMode.On,
            EmailNotificationChannel.Covers(t) ? preferences?.WantsEmail(t) ?? true : null))]);
}
