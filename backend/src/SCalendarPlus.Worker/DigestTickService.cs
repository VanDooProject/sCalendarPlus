using SCalendarPlus.Application.Digests;

namespace SCalendarPlus.Worker;

/// <summary>Queues due digests.</summary>
internal sealed class DigestTickService(IServiceScopeFactory scopes, TimeProvider time, ILogger<DigestTickService> logger)
    : TickService(TimeSpan.FromMinutes(5), scopes, time, logger)
{
    protected override Task TickAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<DigestService>().EnqueueDueAsync(cancellationToken);
}
