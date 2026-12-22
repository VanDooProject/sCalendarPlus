using SCalendarPlus.Application.Reminders;

namespace SCalendarPlus.Worker;

/// <summary>Queues due reminders. They are due to the minute; half of that leaves time for the queue and the delivery.</summary>
internal sealed class ReminderTickService(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReminderTickService> logger)
    : TickService(TimeSpan.FromSeconds(30), scopes, time, logger)
{
    protected override Task TickAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<ReminderService>().EnqueueDueAsync(cancellationToken);
}
