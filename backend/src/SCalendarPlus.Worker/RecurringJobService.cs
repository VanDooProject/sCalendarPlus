using SCalendarPlus.Application.Jobs;

namespace SCalendarPlus.Worker;

/// <summary>Keeps the next run of every recurring job enqueued: once at start, then every few minutes.</summary>
internal sealed partial class RecurringJobService(IServiceScopeFactory scopes, ILogger<RecurringJobService> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RecurringJobScheduler>().EnqueueNextAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A database outage must not stop the worker; the next round tries again.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }

            try
            {
                await Task.Delay(_interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Scheduling recurring jobs failed; trying again in a few minutes")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
