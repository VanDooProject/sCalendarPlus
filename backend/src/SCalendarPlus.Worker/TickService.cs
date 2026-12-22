namespace SCalendarPlus.Worker;

/// <summary>Runs <see cref="TickAsync"/> at the start and then every <paramref name="interval"/>, in a scope of its own; a failed run is logged and the next one tries again.</summary>
internal abstract partial class TickService(TimeSpan interval, IServiceScopeFactory scopes, TimeProvider time, ILogger logger) : BackgroundService
{
    protected abstract Task TickAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval, time);
        try
        {
            do
            {
                await RunAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await TickAsync(scope.ServiceProvider, cancellationToken).ConfigureAwait(false);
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
            LogTickError(logger, ex, GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "{Service} failed; retrying at the next tick")]
    private static partial void LogTickError(ILogger logger, Exception exception, string service);
}
