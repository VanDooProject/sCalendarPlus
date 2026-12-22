using SCalenderPlus.Application.Reminders;

namespace SCalenderPlus.Worker;

/// <summary>Queues due reminders every <see cref="Interval"/>.</summary>
internal sealed partial class ReminderTickService(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReminderTickService> logger) : BackgroundService
{
    /// <summary>Reminders are due to the minute; half of that leaves time for the queue and the delivery.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            do
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<ReminderService>().EnqueueDueAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The next tick tries again (database outage).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogTickError(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not queue due reminders; retrying at the next tick")]
    private static partial void LogTickError(ILogger logger, Exception exception);
}
