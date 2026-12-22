using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Notifications;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Reminders;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Notifications;

namespace SCalendarPlus.Application.Telegram;

/// <summary>Payload of <c>telegram.send</c>. The chat is looked up when sending, so unlinking stops queued messages.</summary>
internal sealed record TelegramMessage(Guid UserId, string Html, bool Silent);

/// <summary>
/// Telegram as a notification channel: queues <c>telegram.send</c> jobs (sent after commit, with retries) for users
/// with a linked chat who have not turned the type off; nothing without a bot. Users who linked the same group chat
/// get one message there.
/// </summary>
public sealed class TelegramNotificationChannel(IAppDbContext db, IJobScheduler jobs, IOptions<TelegramOptions> options) : INotificationChannel
{
    /// <summary>Like emails: 8 attempts span about two hours.</summary>
    public const int MaxAttempts = 8;

    public async Task QueueAsync(
        IReadOnlyCollection<UserSummary> users,
        NotificationType type,
        Func<UserSummary, EmailTemplate> render,
        NotificationSubject? subject,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(render);
        if (!options.Value.Enabled || users.Count == 0)
        {
            return;
        }

        var byId = users.DistinctBy(u => u.Id).ToDictionary(u => u.Id);
        var ids = byId.Keys.ToList();
        var links = await db.TelegramLinks.AsNoTracking()
            .Where(l => ids.Contains(l.UserId) && l.ChatId != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var recipients = links
            .Select(l => (l.UserId, l.ChatId, Mode: l.ModeOf(type)))
            .Where(r => r.Mode != TelegramMode.Off)
            .OrderBy(r => r.Mode) // in a shared chat "with sound" wins over "silent"
            .ThenBy(r => r.UserId)
            .DistinctBy(r => r.ChatId);
        foreach (var (userId, _, mode) in recipients)
        {
            jobs.Enqueue(
                SendTelegramJobHandler.JobType,
                new TelegramMessage(userId, TelegramHtml.Render(render(byId[userId]).OutsideApp(ReminderNotice.IsGerman(byId[userId]))), mode == TelegramMode.Silent),
                new EnqueueOptions(MaxAttempts: MaxAttempts));
        }
    }
}

/// <summary>Worker side of <see cref="TelegramNotificationChannel"/>: delivers the queued message to the chat linked now.</summary>
internal sealed partial class SendTelegramJobHandler(
    IAppDbContext db,
    ITelegramBot bot,
    IOptions<TelegramOptions> options,
    IClock clock,
    ILogger<SendTelegramJobHandler> logger) : JobHandler<TelegramMessage>
{
    public const string JobType = "telegram.send";

    public override string Type => JobType;

    protected override async Task HandleAsync(TelegramMessage payload, JobContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return; // queued before the bot was removed from the configuration
        }

        var link = await db.TelegramLinks.SingleOrDefaultAsync(l => l.UserId == payload.UserId, cancellationToken).ConfigureAwait(false);
        if (link?.ChatId is not { } chatId)
        {
            return;
        }

        try
        {
            var result = await bot.SendAsync(chatId, payload.Html, payload.Silent, cancellationToken).ConfigureAwait(false);
            if (result is { Status: TelegramSendStatus.ChatMoved, NewChatId: { } newChatId })
            {
                // Everyone who linked this group moves along; saved first, so a retry already uses the new id.
                await db.TelegramLinks.Where(l => l.ChatId == chatId)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.ChatId, newChatId), cancellationToken).ConfigureAwait(false);
                result = await bot.SendAsync(newChatId, payload.Html, payload.Silent, cancellationToken).ConfigureAwait(false);
            }

            if (result.Status == TelegramSendStatus.ChatGone)
            {
                // The settings page then shows "not linked" instead of a link that delivers nothing.
                link.Unlink(clock.Now());
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                LogChatGone(logger, payload.UserId);
            }
        }
        catch (TelegramApiException ex) when (ex.IsPermanent)
        {
            throw new PermanentJobFailureException($"Telegram rejected the message: {ex.Message}", ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Telegram chat of user {UserId} is gone (bot blocked or removed): unlinked")]
    private static partial void LogChatGone(ILogger logger, Guid userId);
}
