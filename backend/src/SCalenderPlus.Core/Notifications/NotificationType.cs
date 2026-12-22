namespace SCalenderPlus.Core.Notifications;

/// <summary>
/// What users get notified about besides account emails (those are never optional). Stored and sent as the names of
/// <see cref="NotificationTypes"/>; the settings page lists every value, so a new one only needs a label there.
/// </summary>
public enum NotificationType
{
    /// <summary>Someone invited the user to a group by email.</summary>
    GroupInvite,

    /// <summary>A reminder the user set on an event.</summary>
    EventReminder,

    /// <summary>Someone invited the user to an event.</summary>
    EventInvite,

    /// <summary>An event the user is invited to moved, or was cancelled or deleted.</summary>
    EventChange,

    /// <summary>The daily or weekly summary of changes (<see cref="DigestFrequency"/>).</summary>
    Digest,

    /// <summary>Imported entries wait for the user's approval.</summary>
    ImportApproval,
}

/// <summary>Wire and storage names (snake case) of <see cref="NotificationType"/>; never rename one.</summary>
public static class NotificationTypes
{
    public static IReadOnlyList<NotificationType> All { get; } = Enum.GetValues<NotificationType>();

    public static string Format(NotificationType type) => type switch
    {
        NotificationType.GroupInvite => "group_invite",
        NotificationType.EventReminder => "event_reminder",
        NotificationType.EventInvite => "event_invite",
        NotificationType.EventChange => "event_change",
        NotificationType.Digest => "digest",
        NotificationType.ImportApproval => "import_approval",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown notification type."),
    };

    public static bool TryParse(string? value, out NotificationType type)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(Format(candidate), value, StringComparison.Ordinal))
            {
                type = candidate;
                return true;
            }
        }

        type = default;
        return false;
    }
}
