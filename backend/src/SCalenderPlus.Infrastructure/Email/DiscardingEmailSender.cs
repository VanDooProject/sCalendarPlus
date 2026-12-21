using Microsoft.Extensions.Logging;
using SCalenderPlus.Application.Email;

namespace SCalenderPlus.Infrastructure.Email;

/// <summary>
/// Sender of the worker with <c>Email__Enabled=false</c>: nothing is queued then, so it only sees jobs queued while
/// email was on. Drops them (logged) instead of failing, so they don't retry against a missing SMTP server.
/// </summary>
internal sealed partial class DiscardingEmailSender(ILogger<DiscardingEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        LogDiscarded(logger);
        return Task.CompletedTask;
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Warning, Message = "Email is disabled (Email:Enabled=false); dropped an email queued before.")]
    private static partial void LogDiscarded(ILogger logger);
}
