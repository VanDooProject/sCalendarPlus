using NodaTime;

namespace SCalenderPlus.Application.Jobs;

/// <summary>
/// A job without payload that runs once a day at <paramref name="TimeUtc"/>. Registered in DI next to its handler;
/// the worker keeps the next run enqueued (<see cref="RecurringJobScheduler"/>).
/// </summary>
public sealed record RecurringJob(string Type, LocalTime TimeUtc)
{
    /// <summary>The first run after <paramref name="now"/>.</summary>
    public Instant NextRun(Instant now)
    {
        var utc = now.InUtc();
        var today = utc.Date.At(TimeUtc).InUtc().ToInstant();
        return today > now ? today : utc.Date.PlusDays(1).At(TimeUtc).InUtc().ToInstant();
    }
}

/// <summary>
/// Enqueues the next run of every <see cref="RecurringJob"/> unless one is already waiting or running. Safe to call
/// often and from several workers: the type is the dedupe key, and a run is only planned for a future time.
/// </summary>
public sealed class RecurringJobScheduler(IEnumerable<RecurringJob> recurringJobs, IJobScheduler jobs, IClock clock)
{
    public async Task EnqueueNextAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetCurrentInstant();
        foreach (var job in recurringJobs)
        {
            await jobs.EnqueueUniqueAsync(job.Type, new { }, job.Type, new EnqueueOptions(RunAt: job.NextRun(now)), cancellationToken).ConfigureAwait(false);
        }
    }
}
