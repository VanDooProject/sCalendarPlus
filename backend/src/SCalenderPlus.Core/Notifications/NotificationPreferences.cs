using NodaTime;

namespace SCalenderPlus.Core.Notifications;

/// <summary>
/// Which notification types a user does not want by email (<c>notification_preferences</c>). Everything is on by
/// default; no row = nothing turned off. Telegram's settings live in <see cref="TelegramLink"/>.
/// </summary>
public sealed class NotificationPreferences
{
    public Guid UserId { get; set; }

    /// <summary>Names (<see cref="NotificationTypes"/>) of the types not sent by email.</summary>
    public List<string> EmailOffTypes { get; set; } = [];

    public Instant UpdatedAt { get; set; }

    public bool WantsEmail(NotificationType type) => !EmailOffTypes.Contains(NotificationTypes.Format(type));

    public void SetEmail(NotificationType type, bool wanted)
    {
        var name = NotificationTypes.Format(type);
        EmailOffTypes = [.. EmailOffTypes.Where(t => t != name), .. wanted ? Array.Empty<string>() : [name]];
    }
}
