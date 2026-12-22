using NodaTime;

namespace SCalendarPlus.Core.Notifications;

/// <summary>
/// Which notification types a user does not want by email or as web push, and their digest (<c>notification_preferences</c>). By
/// default every type is on and the digest is off; no row = the defaults. Telegram's settings live in <see cref="TelegramLink"/>.
/// </summary>
public sealed class NotificationPreferences
{
    public Guid UserId { get; set; }

    /// <summary>Names (<see cref="NotificationTypes"/>) of the types not sent by email.</summary>
    public List<string> EmailOffTypes { get; set; } = [];

    /// <summary>Names of the types not sent to the user's browsers.</summary>
    public List<string> PushOffTypes { get; set; } = [];

    public DigestFrequency Digest { get; set; }

    /// <summary>The next digest covers changes from here on.</summary>
    public Instant? DigestSince { get; set; }

    /// <summary>Null while the digest is off. A new time zone counts from the digest after this one.</summary>
    public Instant? DigestNextAt { get; set; }

    public Instant UpdatedAt { get; set; }

    public bool WantsEmail(NotificationType type) => !EmailOffTypes.Contains(NotificationTypes.Format(type));

    public bool WantsPush(NotificationType type) => !PushOffTypes.Contains(NotificationTypes.Format(type));

    public void SetEmail(NotificationType type, bool wanted) => EmailOffTypes = Set(EmailOffTypes, type, wanted);

    public void SetPush(NotificationType type, bool wanted) => PushOffTypes = Set(PushOffTypes, type, wanted);

    private static List<string> Set(List<string> off, NotificationType type, bool wanted)
    {
        var name = NotificationTypes.Format(type);
        return [.. off.Where(t => t != name), .. wanted ? Array.Empty<string>() : [name]];
    }
}
