using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Telegram;

namespace SCalenderPlus.Infrastructure.Telegram;

/// <summary>
/// Minimal client of the Telegram Bot API (https://core.telegram.org/bots/api). The token is part of every request
/// URL, so the registration (<c>AddTelegram</c>) turns off HTTP logging and tracing for this client.
/// </summary>
internal sealed class TelegramBot(HttpClient http, IOptions<TelegramOptions> options, TelegramBotIdentity identity) : ITelegramBot
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Messages only (chat linking).</summary>
    private static readonly string[] _allowedUpdates = ["message"];

    public async Task<string> GetUsernameAsync(CancellationToken cancellationToken = default)
    {
        if (identity.Username is { } cached)
        {
            return cached;
        }

        var me = Require(await CallAsync<User>("getMe", new { }, cancellationToken).ConfigureAwait(false));
        return identity.Username = me.Username ?? throw new TelegramApiException("The bot has no username.");
    }

    public async Task<TelegramSendResult> SendAsync(long chatId, string html, bool silent, CancellationToken cancellationToken = default)
    {
        var response = await CallAsync<JsonElement>(
            "sendMessage",
            new
            {
                ChatId = chatId,
                Text = html,
                ParseMode = "HTML",
                LinkPreviewOptions = new { IsDisabled = true },
                DisableNotification = silent,
            },
            cancellationToken).ConfigureAwait(false);
        if (response.Ok)
        {
            return new TelegramSendResult(TelegramSendStatus.Sent);
        }

        if (response.Parameters?.MigrateToChatId is { } newChatId)
        {
            return new TelegramSendResult(TelegramSendStatus.ChatMoved, newChatId);
        }

        // 403: blocked by the user, kicked from the group, account deleted. "chat not found" is a plain 400.
        return response.ErrorCode == (int)HttpStatusCode.Forbidden || response.Description?.Contains("chat not found", StringComparison.OrdinalIgnoreCase) == true
            ? new TelegramSendResult(TelegramSendStatus.ChatGone)
            : throw Failure(response);
    }

    public async Task SetWebhookAsync(Uri url, string secret, CancellationToken cancellationToken = default) =>
        Require(await CallAsync<JsonElement>(
            "setWebhook",
            new { Url = url.AbsoluteUri, SecretToken = secret, AllowedUpdates = _allowedUpdates },
            cancellationToken).ConfigureAwait(false));

    private async Task<Response<T>> CallAsync<T>(string method, object body, CancellationToken cancellationToken)
    {
        // Absolute: relative to a base address, "bot123:AA…/getMe" would parse as a URI with the scheme "bot123".
        var settings = options.Value;
        var url = new Uri($"{settings.ApiBaseUrl.TrimEnd('/')}/bot{settings.BotToken!.Trim()}/{method}");
        using var response = await http.PostAsJsonAsync(url, body, _json, cancellationToken).ConfigureAwait(false);
        try
        {
            if (await response.Content.ReadFromJsonAsync<Response<T>>(_json, cancellationToken).ConfigureAwait(false) is { } result
                && (result.Ok || result.ErrorCode != 0))
            {
                return result;
            }
        }
        catch (JsonException)
        {
            // Not from Telegram, e.g. the HTML error page of a proxy.
        }

        throw new TelegramApiException((int)response.StatusCode, $"Unexpected answer (HTTP {(int)response.StatusCode}) to {method}.");
    }

    private static T Require<T>(Response<T> response) => response is { Ok: true, Result: { } result } ? result : throw Failure(response);

    private static TelegramApiException Failure<T>(Response<T> response) => new(response.ErrorCode, response.Description ?? $"Error {response.ErrorCode}.");

    private sealed record Response<T>(bool Ok, T? Result, int ErrorCode, string? Description, ResponseParameters? Parameters);

    private sealed record ResponseParameters(long? MigrateToChatId);

    private sealed record User(string? Username);
}

/// <summary>The bot's username, asked once per process (it belongs to the configured token).</summary>
internal sealed class TelegramBotIdentity
{
    private volatile string? _username;

    public string? Username
    {
        get => _username;
        set => _username = value;
    }
}
