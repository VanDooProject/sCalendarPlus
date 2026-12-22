using NodaTime;

namespace SCalendarPlus.Core.Notifications;

/// <summary>
/// A notification in the app's list (<c>notifications</c>, data-model.md §6), rendered in the user's language when it
/// was sent. When it is about an event it is only shown while the user may read that event.
/// </summary>
public sealed class Notification
{
    public const int TitleMaxLength = 500;
    public const int TextMaxLength = 2000;
    public const int LinkMaxLength = 2000;

    /// <summary>Older ones are deleted, read or not.</summary>
    public static readonly Duration Retention = Duration.FromDays(90);

    /// <summary>UUIDv7, so ids sort by time.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    /// <summary>Name of the type (<see cref="NotificationTypes"/>).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The event it is about; no foreign key: rows of deleted events are hidden and expire.</summary>
    public Guid? EventId { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>Paragraphs, separated by line breaks.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Path and query in the web app.</summary>
    public string? Link { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant? ReadAt { get; set; }
}
