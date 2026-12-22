using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Telegram;

/// <param name="Available">The instance has a bot and a public HTTPS URL, so chats can be linked.</param>
/// <param name="ChatName">User name or group title of the linked chat.</param>
public sealed record TelegramStatus(bool Available, bool Linked, string? ChatName, Instant? LinkedAt);

public sealed record NotificationTypeSetting(NotificationType Type, TelegramMode Telegram);

public sealed record NotificationSettings(TelegramStatus Telegram, IReadOnlyList<NotificationTypeSetting> Types);

/// <summary>The one-time ways to link a chat; valid until <paramref name="ExpiresAt"/>, a new one replaces it.</summary>
/// <param name="Url">Opens the private chat with the bot.</param>
/// <param name="GroupUrl">Adds the bot to a group and links the group.</param>
/// <param name="Command">What the links send; typing it into a chat with the bot works too.</param>
public sealed record TelegramLinkInvitation(Uri Url, Uri GroupUrl, string Command, string BotUsername, Instant ExpiresAt);

/// <summary>A message sent to the bot (the webhook's <c>message</c>).</summary>
/// <param name="LanguageCode">The sender's Telegram language, for replies to chats that are not linked.</param>
public sealed record IncomingTelegramMessage(long ChatId, string? ChatName, string? Text, string? LanguageCode);

/// <summary>
/// The user's Telegram settings and the linking of chats: <see cref="CreateLinkAsync"/> hands out a deep link with a
/// one-time code, Telegram sends <c>/start &lt;code&gt;</c> to the bot, and the webhook passes it to
/// <see cref="HandleMessageAsync"/>, which stores the chat. <c>/stop</c> in the chat unlinks it.
/// </summary>
public sealed class TelegramLinkService(
    IAppDbContext db,
    ITelegramBot bot,
    IUserDirectory users,
    IJobScheduler jobs,
    IAuditLog audit,
    IOptions<TelegramOptions> options,
    IOptions<AppOptions> app,
    IOptions<BrandOptions> brand,
    IClock clock)
{
    /// <summary>Below <c>App:PublicBaseUrl</c>.</summary>
    public const string WebhookPath = "/api/v1/telegram/webhook";

    /// <summary>Where Telegram posts messages, or null when it cannot (no bot, or the instance has no HTTPS URL).</summary>
    public static Uri? WebhookUrl(TelegramOptions telegram, AppOptions app)
    {
        ArgumentNullException.ThrowIfNull(telegram);
        ArgumentNullException.ThrowIfNull(app);
        return telegram.Enabled && Uri.TryCreate(app.PublicBaseUrl.TrimEnd('/') + WebhookPath, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url
            : null;
    }

    private string ProductHtml => TelegramHtml.Encode(brand.Value.ProductName);

    private bool Available => WebhookUrl(options.Value, app.Value) is not null;

    public async Task<NotificationSettings> GetSettingsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var link = await db.TelegramLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
        return ViewOf(link);
    }

    /// <summary>Changes the listed types; the others keep their setting.</summary>
    /// <param name="precondition">Checks If-Match against the current settings; throws to refuse.</param>
    public Task<NotificationSettings> UpdateTypesAsync(
        Guid userId,
        IReadOnlyCollection<NotificationTypeSetting> changes,
        Action<NotificationSettings>? precondition = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return ChangeAsync(
            userId,
            link =>
            {
                precondition?.Invoke(ViewOf(link));
                foreach (var change in changes)
                {
                    link.SetMode(change.Type, change.Telegram);
                }

                return ViewOf(link);
            },
            cancellationToken);
    }

    /// <exception cref="AppException"><c>conflict</c> without a bot, <c>service_unavailable</c> when Telegram does not answer.</exception>
    public async Task<TelegramLinkInvitation> CreateLinkAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!Available)
        {
            throw new AppException(ErrorCodes.Conflict, "Telegram is not set up on this instance.");
        }

        string username;
        try
        {
            username = await bot.GetUsernameAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TelegramApiException or HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AppException(ErrorCodes.ServiceUnavailable, "Telegram cannot be reached right now. Try again later.");
        }

        // 32 characters of base64url: Telegram allows 64 of A-Z a-z 0-9 _ - in a start parameter.
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        var expiresAt = clock.Now() + TelegramLink.CodeLifetime;
        await ChangeAsync(
            userId,
            link =>
            {
                link.CodeHash = HashCode(code);
                link.CodeExpiresAt = expiresAt;
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        var chat = $"https://t.me/{Uri.EscapeDataString(username)}";
        return new TelegramLinkInvitation(new Uri($"{chat}?start={code}"), new Uri($"{chat}?startgroup={code}"), $"/start {code}", username, expiresAt);
    }

    /// <summary>Forgets the chat and a pending code; the chosen types stay (idempotent).</summary>
    public async Task UnlinkAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var link = await db.TelegramLinks.SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return;
        }

        link.CodeHash = null;
        link.CodeExpiresAt = null;
        Unlink(link);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a test message to the linked chat (one at a time).</summary>
    /// <exception cref="AppException"><c>conflict</c> when no chat is linked or the instance has no bot.</exception>
    public async Task SendTestAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled || !await db.TelegramLinks.AnyAsync(l => l.UserId == userId && l.ChatId != null, cancellationToken).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.Conflict, "Link a Telegram chat first.");
        }

        var user = (await users.GetAsync([userId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(userId);
        var template = IsGerman(user?.Locale)
            ? new EmailTemplate(brand.Value, "Testnachricht", [$"Benachrichtigungen von {brand.Value.ProductName} kommen in diesem Chat an."])
            : new EmailTemplate(brand.Value, "Test message", [$"Notifications from {brand.Value.ProductName} arrive in this chat."]);
        await jobs.EnqueueUniqueAsync(
            SendTelegramJobHandler.JobType,
            new TelegramMessage(userId, TelegramHtml.Render(template), Silent: false),
            $"telegram.test:{userId}",
            new EnqueueOptions(MaxAttempts: 3),
            cancellationToken).ConfigureAwait(false);
    }

    /// <returns>The reply for the chat (Telegram HTML), or null to stay silent.</returns>
    public async Task<string?> HandleMessageAsync(IncomingTelegramMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var (command, argument) = ParseCommand(message.Text);
        return command switch
        {
            "/start" => await StartAsync(message, argument, cancellationToken).ConfigureAwait(false),
            "/stop" => await StopAsync(message, cancellationToken).ConfigureAwait(false),
            _ => null,
        };
    }

    /// <summary><c>/start@MyBot abc</c> → (<c>/start</c>, <c>abc</c>); clients add the bot name in groups.</summary>
    internal static (string? Command, string? Argument) ParseCommand(string? text)
    {
        var parts = (text ?? string.Empty).Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts is [['/', ..] command, ..]
            ? (command.Split('@')[0].ToLowerInvariant(), parts.Length > 1 ? parts[1] : null)
            : (null, null);
    }

    private async Task<string> StartAsync(IncomingTelegramMessage message, string? code, CancellationToken cancellationToken)
    {
        var german = IsGerman(message.LanguageCode);
        if (code is null)
        {
            return german
                ? $"👋 Dies ist der Bot von {ProductHtml}.\n\nUm hier Benachrichtigungen zu bekommen, öffne in {ProductHtml} <b>Einstellungen → Benachrichtigungen</b> und verknüpfe Telegram."
                : $"👋 This is the bot of {ProductHtml}.\n\nTo get notifications here, open <b>Settings → Notifications</b> in {ProductHtml} and link Telegram.";
        }

        var hash = HashCode(code);
        var now = clock.Now();
        var link = await db.TelegramLinks.SingleOrDefaultAsync(l => l.CodeHash == hash && l.CodeExpiresAt > now, cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return german
                ? $"❌ Dieser Link ist ungültig oder abgelaufen. Erstelle in {ProductHtml} unter <b>Einstellungen → Benachrichtigungen</b> einen neuen."
                : $"❌ This link is invalid or expired. Create a new one in {ProductHtml} under <b>Settings → Notifications</b>.";
        }

        link.Link(message.ChatId, message.ChatName, now);
        audit.Record(AccountAuditActions.TelegramLinked, AccountAuditActions.ResourceType, link.UserId.ToString(), null, new { link.ChatId, link.ChatName }, link.UserId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var user = (await users.GetAsync([link.UserId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(link.UserId);
        var name = brand.Value.DiscreetMessages ? string.Empty : TelegramHtml.Encode(user?.DisplayName ?? string.Empty);
        return (IsGerman(user?.Locale), name.Length > 0) switch
        {
            (true, true) => $"✅ Verknüpft mit dem {ProductHtml}-Konto von <b>{name}</b>. Benachrichtigungen kommen ab jetzt hier an. Mit /stop hebst du die Verknüpfung auf.",
            (true, false) => $"✅ Verknüpft mit deinem {ProductHtml}-Konto. Benachrichtigungen kommen ab jetzt hier an. Mit /stop hebst du die Verknüpfung auf.",
            (false, true) => $"✅ Linked to the {ProductHtml} account of <b>{name}</b>. Notifications arrive here from now on. Send /stop to unlink.",
            (false, false) => $"✅ Linked to your {ProductHtml} account. Notifications arrive here from now on. Send /stop to unlink.",
        };
    }

    /// <summary>Unlinks everyone who linked this chat (a group can be linked by several users).</summary>
    private async Task<string> StopAsync(IncomingTelegramMessage message, CancellationToken cancellationToken)
    {
        var links = await db.TelegramLinks.Where(l => l.ChatId == message.ChatId).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var link in links)
        {
            Unlink(link);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (IsGerman(message.LanguageCode), links.Count > 0) switch
        {
            (true, true) => "🔕 Verknüpfung aufgehoben. Hier kommen keine Benachrichtigungen mehr an.",
            (true, false) => "Dieser Chat ist nicht verknüpft.",
            (false, true) => "🔕 Unlinked. This chat gets no more notifications.",
            _ => "This chat is not linked.",
        };
    }

    private void Unlink(TelegramLink link)
    {
        if (link.ChatId is null)
        {
            return;
        }

        audit.Record(AccountAuditActions.TelegramUnlinked, AccountAuditActions.ResourceType, link.UserId.ToString(), new { link.ChatId, link.ChatName }, null, link.UserId);
        link.Unlink(clock.Now());
    }

    /// <summary>Applies <paramref name="change"/> to the user's row, created on first use (locked: no duplicate insert).</summary>
    private Task<T> ChangeAsync<T>(Guid userId, Func<TelegramLink, T> change, CancellationToken cancellationToken) =>
        db.InTransactionAsync(
            async ct =>
            {
                await db.LockAsync(userId, ct).ConfigureAwait(false);
                var link = await db.TelegramLinks.SingleOrDefaultAsync(l => l.UserId == userId, ct).ConfigureAwait(false);
                if (link is null)
                {
                    link = new TelegramLink { UserId = userId };
                    db.TelegramLinks.Add(link);
                }

                var result = change(link);
                link.UpdatedAt = clock.Now();
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return result;
            },
            cancellationToken);

    private NotificationSettings ViewOf(TelegramLink? link) => new(
        new TelegramStatus(Available, link?.ChatId is not null, link?.ChatName, link?.LinkedAt),
        [.. NotificationTypes.All.Select(t => new NotificationTypeSetting(t, link?.ModeOf(t) ?? TelegramMode.On))]);

    private static byte[] HashCode(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));

    /// <summary>Account locales (<c>de</c>) and Telegram's language codes (<c>de</c>, <c>de-AT</c>).</summary>
    private static bool IsGerman(string? language) => language?.StartsWith("de", StringComparison.OrdinalIgnoreCase) == true;
}
