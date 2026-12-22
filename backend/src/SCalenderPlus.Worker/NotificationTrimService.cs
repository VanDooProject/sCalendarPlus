using SCalenderPlus.Application.Notifications;

namespace SCalenderPlus.Worker;

/// <summary>Deletes expired notifications.</summary>
internal sealed class NotificationTrimService(IServiceScopeFactory scopes, TimeProvider time, ILogger<NotificationTrimService> logger)
    : TickService(TimeSpan.FromHours(6), scopes, time, logger)
{
    protected override Task TickAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<NotificationService>().TrimAsync(cancellationToken);
}
