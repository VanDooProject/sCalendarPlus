using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Telegram;

namespace SCalenderPlus.Infrastructure.Telegram;

/// <summary>
/// Worker only: registers the webhook when the worker starts, so a new token or public URL needs no manual step.
/// Idempotent (several workers may do it) and retried while Telegram is not reachable; the worker runs on meanwhile.
/// </summary>
internal sealed partial class TelegramWebhookRegistration(
    ITelegramBot bot,
    IOptions<TelegramOptions> options,
    IOptions<AppOptions> app,
    TimeProvider time,
    ILogger<TelegramWebhookRegistration> logger) : BackgroundService
{
    private static readonly TimeSpan _firstDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan _maxDelay = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        if (TelegramLinkService.WebhookUrl(options.Value, app.Value) is not { } url)
        {
            LogNoHttps(logger);
            return;
        }

        for (var delay = _firstDelay; ; delay = delay * 2 < _maxDelay ? delay * 2 : _maxDelay)
        {
            try
            {
                await bot.SetWebhookAsync(url, options.Value.WebhookSecret(), stoppingToken).ConfigureAwait(false);
                LogRegistered(logger, url);
                return;
            }
            catch (TelegramApiException ex) when (ex.StatusCode is 401 or 404)
            {
                LogTokenRejected(logger, ex.Message);
                return;
            }
#pragma warning disable CA1031 // Telegram must never stop the worker (an exception here would shut the host down).
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                LogRetry(logger, ex, delay);
            }

            await Task.Delay(delay, time, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Telegram webhook registered: {Url}")]
    private static partial void LogRegistered(ILogger logger, Uri url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telegram needs a public https:// App:PublicBaseUrl: users cannot link chats")]
    private static partial void LogNoHttps(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Telegram rejected Telegram:BotToken ({Reason}): check the token")]
    private static partial void LogTokenRejected(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registering the Telegram webhook failed, trying again in {Delay}")]
    private static partial void LogRetry(ILogger logger, Exception exception, TimeSpan delay);
}
