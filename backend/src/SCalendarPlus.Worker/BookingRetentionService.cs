using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Jobs;

namespace SCalendarPlus.Worker;

/// <summary>Queues the deletion of expired guest data every hour; with several workers one job at a time.</summary>
internal sealed partial class BookingRetentionService(IServiceScopeFactory scopes, ILogger<BookingRetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            do
            {
                await QueueAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task QueueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<IJobScheduler>()
                    .EnqueueUniqueAsync(BookingRetentionJobHandler.JobType, new BookingRetention(), BookingRetentionJobHandler.JobType, cancellationToken: cancellationToken).ConfigureAwait(false);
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
            LogError(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not queue the deletion of expired guest data; retrying at the next tick")]
    private static partial void LogError(ILogger logger, Exception exception);
}
