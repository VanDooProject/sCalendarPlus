namespace SCalenderPlus.Core.Notifications;

/// <summary>How a notification type arrives in the linked Telegram chat.</summary>
public enum TelegramMode
{
    /// <summary>With sound (default).</summary>
    On,

    /// <summary>Delivered without sound.</summary>
    Silent,

    /// <summary>Not sent.</summary>
    Off,
}

/// <summary>Wire names of <see cref="TelegramMode"/>.</summary>
public static class TelegramModes
{
    public static string Format(TelegramMode mode) => mode switch
    {
        TelegramMode.On => "on",
        TelegramMode.Silent => "silent",
        TelegramMode.Off => "off",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown Telegram mode."),
    };

    public static bool TryParse(string? value, out TelegramMode mode)
    {
        (var known, mode) = value switch
        {
            "on" => (true, TelegramMode.On),
            "silent" => (true, TelegramMode.Silent),
            "off" => (true, TelegramMode.Off),
            _ => (false, default),
        };
        return known;
    }
}
