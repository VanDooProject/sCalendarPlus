using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Digests;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Push;
using SCalenderPlus.Application.Reminders;
using SCalenderPlus.Application.Telegram;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Notifications;

/// <param name="Email">Null: not optional, this type has its own email (<see cref="EmailNotificationChannel"/>).</param>
/// <param name="Push">Null: never sent to browsers (digests).</param>
public sealed record NotificationTypeSetting(NotificationType Type, TelegramMode Telegram, bool? Email, bool? Push);

/// <summary>A change of one type; null members stay as they are.</summary>
public sealed record NotificationTypeChange(NotificationType Type, TelegramMode? Telegram, bool? Email, bool? Push);

/// <param name="PushKey">What browsers subscribe with; null: the instance has no web push.</param>
/// <param name="Digest">As chosen; on Free, daily digests are sent weekly.</param>
public sealed record NotificationSettings(TelegramStatus Telegram, string? PushKey, IReadOnlyList<NotificationTypeSetting> Types, DigestFrequency Digest);

/// <summary>Which notification types reach the user by email, in Telegram and in their browsers, and how often they get a digest.</summary>
public sealed class NotificationSettingsService(IAppDbContext db, TelegramLinkService telegram, PushSubscriptionService push, IUserDirectory users, IEntitlementService entitlements, IClock clock)
{
    public async Task<NotificationSettings> GetAsync(Guid userId, CancellationToken cancellationToken = default) => ViewOf(
        await db.TelegramLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false),
        await db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken).ConfigureAwait(false));

    /// <summary>Changes the listed types and, unless null, the digest; the rest keeps its setting.</summary>
    /// <param name="precondition">Checks If-Match against the current settings; throws to refuse.</param>
    public Task<NotificationSettings> UpdateAsync(
        Guid userId,
        IReadOnlyCollection<NotificationTypeChange> changes,
        DigestFrequency? digest = null,
        Action<NotificationSettings>? precondition = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Any(c => c.Email is not null && !EmailNotificationChannel.Covers(c.Type)))
        {
            throw Validation.Failed("types", "The email of this type cannot be turned off.");
        }

        if (changes.Any(c => c.Push is not null && !PushNotificationChannel.Covers(c.Type)))
        {
            throw Validation.Failed("types", "This type is not sent to browsers.");
        }

        return ChangeAsync(userId, changes, digest, precondition, cancellationToken);
    }

    private async Task<NotificationSettings> ChangeAsync(
        Guid userId,
        IReadOnlyCollection<NotificationTypeChange> changes,
        DigestFrequency? digest,
        Action<NotificationSettings>? precondition,
        CancellationToken cancellationToken)
    {
        if (digest is { } wantedDigest)
        {
            var plan = (await entitlements.GetAsync(userId, cancellationToken).ConfigureAwait(false)).Plan;
            if (DigestService.Allowed(plan, wantedDigest) != wantedDigest)
            {
                throw new AppException(
                    ErrorCodes.FeatureNotInPlan,
                    "Daily digests are not part of your plan.",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["feature"] = "daily_digest" });
            }
        }

        var zone = ReminderNotice.ZoneOf((await users.GetAsync([userId], cancellationToken).ConfigureAwait(false))[userId]);
        return await telegram.ChangeAsync(
            userId,
            async (link, ct) =>
            {
                var preferences = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId, ct).ConfigureAwait(false);
                precondition?.Invoke(ViewOf(link, preferences));
                if (preferences is null && (digest is not null || changes.Any(c => c.Email is not null || c.Push is not null)))
                {
                    preferences = new NotificationPreferences { UserId = userId };
                    db.NotificationPreferences.Add(preferences);
                }

                foreach (var change in changes)
                {
                    if (change.Telegram is { } mode)
                    {
                        link.SetMode(change.Type, mode);
                    }

                    if (change.Email is { } wanted)
                    {
                        preferences!.SetEmail(change.Type, wanted);
                        preferences.UpdatedAt = clock.Now();
                    }

                    if (change.Push is { } pushed)
                    {
                        preferences!.SetPush(change.Type, pushed);
                        preferences.UpdatedAt = clock.Now();
                    }
                }

                if (digest is { } frequency && frequency != preferences!.Digest)
                {
                    var now = clock.Now();
                    preferences.DigestSince = preferences.Digest == DigestFrequency.Off ? now : preferences.DigestSince;
                    preferences.Digest = frequency;
                    preferences.DigestNextAt = DigestFrequencies.Next(frequency, zone, now);
                    preferences.UpdatedAt = now;
                }

                return ViewOf(link, preferences);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private NotificationSettings ViewOf(TelegramLink? link, NotificationPreferences? preferences) => new(
        telegram.StatusOf(link),
        push.PublicKey,
        [.. NotificationTypes.All.Select(t => new NotificationTypeSetting(
            t,
            link?.ModeOf(t) ?? TelegramMode.On,
            EmailNotificationChannel.Covers(t) ? preferences?.WantsEmail(t) ?? true : null,
            PushNotificationChannel.Covers(t) ? preferences?.WantsPush(t) ?? true : null))],
        preferences?.Digest ?? DigestFrequency.Off);
}
