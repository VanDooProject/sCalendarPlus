namespace SCalendarPlus.Application.Telegram;

/// <summary>The Telegram Bot API calls the app needs (implemented in Infrastructure, <c>Telegram__*</c>).</summary>
public interface ITelegramBot
{
    /// <summary>The bot's username without @ (cached after the first call), for deep links.</summary>
    /// <exception cref="TelegramApiException">Telegram rejected the call.</exception>
    Task<string> GetUsernameAsync(CancellationToken cancellationToken = default);

    /// <param name="html">Telegram's HTML subset (<see cref="TelegramHtml"/>).</param>
    /// <exception cref="TelegramApiException">Telegram rejected the message for another reason than the chat.</exception>
    Task<TelegramSendResult> SendAsync(long chatId, string html, bool silent, CancellationToken cancellationToken = default);

    /// <summary>Makes Telegram post messages to <paramref name="url"/> with <paramref name="secret"/> in the header (idempotent).</summary>
    Task SetWebhookAsync(Uri url, string secret, CancellationToken cancellationToken = default);
}

public enum TelegramSendStatus
{
    Sent,

    /// <summary>The user blocked the bot, removed it from the group or the chat no longer exists.</summary>
    ChatGone,

    /// <summary>The group became a supergroup with a new id: send there instead.</summary>
    ChatMoved,
}

/// <param name="NewChatId">Set with <see cref="TelegramSendStatus.ChatMoved"/>.</param>
public readonly record struct TelegramSendResult(TelegramSendStatus Status, long? NewChatId = null);

/// <summary>Telegram answered a call with an error. The message never contains the token.</summary>
public sealed class TelegramApiException : Exception
{
    public TelegramApiException()
    {
    }

    public TelegramApiException(string message)
        : base(message)
    {
    }

    public TelegramApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TelegramApiException(int statusCode, string message)
        : base(message) => StatusCode = statusCode;

    /// <summary>Telegram's <c>error_code</c> (an HTTP status).</summary>
    public int StatusCode { get; }

    /// <summary>Trying the same call again cannot help (rejected content or token); 429 and 5xx can.</summary>
    public bool IsPermanent => StatusCode is >= 400 and < 500 and not 429;
}
