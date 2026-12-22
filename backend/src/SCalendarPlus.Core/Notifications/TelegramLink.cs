using NodaTime;

namespace SCalendarPlus.Core.Notifications;

/// <summary>
/// A user's Telegram settings (<c>telegram_links</c>, data-model.md §2): the linked chat, a pending one-time link
/// code and the notification types that differ from the default (<see cref="TelegramMode.On"/>). Unlinking keeps the
/// row and with it the chosen types.
/// </summary>
public sealed class TelegramLink
{
    public const int ChatNameMaxLength = 200;

    public static readonly Duration CodeLifetime = Duration.FromMinutes(15);

    public Guid UserId { get; set; }

    /// <summary>Private chat (positive) or group (negative) that gets the notifications; null = not linked.</summary>
    public long? ChatId { get; set; }

    /// <summary>User name or group title, for display only.</summary>
    public string? ChatName { get; set; }

    public Instant? LinkedAt { get; set; }

    /// <summary>SHA-256 of the pending one-time code of the deep link; the code itself is shown once.</summary>
    public byte[]? CodeHash { get; set; }

    public Instant? CodeExpiresAt { get; set; }

    /// <summary>Names (<see cref="NotificationTypes"/>) of the types sent without sound.</summary>
    public List<string> SilentTypes { get; set; } = [];

    /// <summary>Names of the types not sent.</summary>
    public List<string> OffTypes { get; set; } = [];

    public Instant UpdatedAt { get; set; }

    public void Link(long chatId, string? chatName, Instant now)
    {
        ChatId = chatId;
        ChatName = chatName is { Length: > ChatNameMaxLength } ? chatName[..ChatNameMaxLength] : chatName;
        LinkedAt = now;
        CodeHash = null;
        CodeExpiresAt = null;
        UpdatedAt = now;
    }

    public void Unlink(Instant now)
    {
        ChatId = null;
        ChatName = null;
        LinkedAt = null;
        UpdatedAt = now;
    }

    public TelegramMode ModeOf(NotificationType type)
    {
        var name = NotificationTypes.Format(type);
        return OffTypes.Contains(name) ? TelegramMode.Off : SilentTypes.Contains(name) ? TelegramMode.Silent : TelegramMode.On;
    }

    public void SetMode(NotificationType type, TelegramMode mode)
    {
        // New lists: EF Core compares the collections by value, but the old ones may be shared with a view.
        var name = NotificationTypes.Format(type);
        SilentTypes = [.. SilentTypes.Where(t => t != name), .. mode == TelegramMode.Silent ? [name] : Array.Empty<string>()];
        OffTypes = [.. OffTypes.Where(t => t != name), .. mode == TelegramMode.Off ? [name] : Array.Empty<string>()];
    }
}
