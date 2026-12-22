using Microsoft.Extensions.Logging;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>
/// Daily <see cref="PlanEnforcementService.EnforceAsync"/> for everyone it may concern: the end of a reverse trial has
/// no event of its own. Owners fail independently; the job fails (and is retried) if any did.
/// </summary>
public sealed partial class PlanEnforcementJobHandler(PlanEnforcementService enforcement, IAppDbContext db, ILogger<PlanEnforcementJobHandler> logger) : IJobHandler
{
    public const string JobType = "plans.enforce";

    public string Type => JobType;

    public async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var owners = await enforcement.FindCandidatesAsync(cancellationToken).ConfigureAwait(false);
        var failed = 0;
        foreach (var owner in owners)
        {
            try
            {
                await enforcement.EnforceAsync(owner, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // One owner's failure must not keep the others from being handled.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                failed++;
                LogFailed(logger, ex, owner);
            }

            db.StopTracking();
        }

        if (failed > 0)
        {
            throw new InvalidOperationException($"Applying the plan limits failed for {failed} of {owners.Count} billing owners.");
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Applying the plan limits of {OwnerId} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid ownerId);
}
