using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;

namespace SCalendarPlus.Application.Telegram;

/// <summary>
/// The instance's Telegram bot (<c>Telegram__*</c>), read by api and worker. Without <see cref="BotToken"/> Telegram
/// is off: nothing is queued and the settings page says so. Every instance needs its own bot, because a bot has
/// exactly one webhook.
/// </summary>
public sealed class TelegramOptions
{
    public const string SectionName = "Telegram";

    /// <summary>Token from @BotFather (<c>123456789:AA…</c>). Secret.</summary>
    [RegularExpression(@"^\s*(\d+:[A-Za-z0-9_-]+)?\s*$", ErrorMessage = "Telegram:BotToken must look like 123456789:AA… (from @BotFather).")]
    public string? BotToken { get; set; }

    /// <summary>Bot API server; only changed for tests or a self-hosted Bot API server.</summary>
    [Required]
    [Url]
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org";

    public bool Enabled => !string.IsNullOrWhiteSpace(BotToken);

    /// <summary>
    /// The secret Telegram sends with every webhook call. Derived from the token, so api (checks it) and worker
    /// (registers it) agree without storing it, and a new token brings a new secret.
    /// </summary>
    public string WebhookSecret() =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(BotToken!.Trim()), "scalenderplus telegram webhook"u8));
}
