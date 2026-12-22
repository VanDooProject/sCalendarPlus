using Microsoft.Extensions.Options;
using SCalenderPlus.Application.Webhooks;

namespace SCalenderPlus.Worker;

/// <summary>Queues a job for every webhook with waiting messages each <see cref="WebhookOptions.TickInterval"/>.</summary>
internal sealed partial class WebhookTickService(
    IServiceScopeFactory scopes,
    IOptions<WebhookOptions> options,
    ILogger<WebhookTickService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.TickInterval);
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
                await scope.ServiceProvider.GetRequiredService<WebhookDispatcher>().EnqueueDueAsync(cancellationToken).ConfigureAwait(false);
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not queue due webhooks; retrying at the next tick")]
    private static partial void LogTickError(ILogger logger, Exception exception);
}
