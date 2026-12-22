using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Telegram;

namespace SCalenderPlus.Api.Notifications;

/// <summary>
/// <c>POST /api/v1/telegram/webhook</c>: messages sent to the bot (chat linking). Not part of the public API, so left
/// out of the OpenAPI document. Authenticated by the secret the worker registered with the webhook, checked before
/// the body is read. The reply to the chat is returned as the response (a Bot API method call), which saves a request.
/// </summary>
internal static class TelegramWebhook
{
    public const string SecretHeader = "X-Telegram-Bot-Api-Secret-Token";

    private const int MaxBodySize = 256 * 1024;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static void MapTelegramWebhook(this RouteGroupBuilder v1) =>
        v1.MapPost("/telegram/webhook", ReceiveAsync)
            .AllowAnonymous()
            .DisableCsrfProtection()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodySize))
            .ExcludeFromDescription();

    private static async Task<IResult> ReceiveAsync(HttpRequest request, IOptions<TelegramOptions> options, TelegramLinkService telegram, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            throw new AppException(ErrorCodes.NotFound);
        }

        if (!CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(request.Headers[SecretHeader].ToString()),
            Encoding.UTF8.GetBytes(options.Value.WebhookSecret())))
        {
            throw new AppException(ErrorCodes.Unauthenticated);
        }

        Update? update;
        try
        {
            update = await JsonSerializer.DeserializeAsync<Update>(request.Body, _json, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new AppException(ErrorCodes.BadRequest, "Not a Telegram update.");
        }

        if (update?.Message is not { Chat: { } chat } message)
        {
            return TypedResults.Ok();
        }

        var reply = await telegram.HandleMessageAsync(
            new IncomingTelegramMessage(chat.Id, chat.DisplayName, message.Text, message.From?.LanguageCode),
            cancellationToken).ConfigureAwait(false);
        return reply is null
            ? TypedResults.Ok()
            : TypedResults.Json(new { Method = "sendMessage", ChatId = chat.Id, Text = reply, ParseMode = "HTML" }, _json);
    }

    private sealed record Update(Message? Message);

    private sealed record Message(Chat? Chat, Sender? From, string? Text);

    private sealed record Sender(string? LanguageCode);

    private sealed record Chat(long Id, string? Title, string? Username, string? FirstName, string? LastName)
    {
        public string DisplayName => Title
            ?? (Username is not null ? "@" + Username : string.Join(' ', new[] { FirstName, LastName }.Where(n => !string.IsNullOrEmpty(n))));
    }
}
