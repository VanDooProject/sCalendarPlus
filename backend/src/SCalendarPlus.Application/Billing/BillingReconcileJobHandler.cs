using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NodaTime;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Billing;

namespace SCalendarPlus.Application.Billing;

/// <summary>
/// Daily comparison with the payment provider, so a lost webhook is repaired within a day, and the seats of
/// Team follow what is used (<see cref="SeatSync"/>). Customers fail
/// independently; the job fails (and is retried) if any did. Subscriptions of deleted accounts and organizations are cancelled. Also trims old event ids.
/// </summary>
public sealed partial class BillingReconcileJobHandler(
    IAppDbContext db,
    IBillingProvider provider,
    SubscriptionSync sync,
    IUserDirectory users,
    SeatSync seats,
    IClock clock,
    ILogger<BillingReconcileJobHandler> logger) : IJobHandler
{
    public const string JobType = "billing.reconcile";

    public string Type => JobType;

    public async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured)
        {
            return;
        }

        var trimBefore = clock.GetCurrentInstant() - SubscriptionSync.EventRetention;
        await db.BillingEvents.Where(e => e.ProcessedAt < trimBefore).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var customers = await db.BillingCustomers.AsNoTracking().OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var failed = 0;
        foreach (var customer in customers)
        {
            try
            {
                if (await IsDeletedAsync(customer, cancellationToken).ConfigureAwait(false))
                {
                    await sync.CancelAllAsync(customer, cancellationToken).ConfigureAwait(false); // e.g. a checkout paid after the deletion
                }
                else
                {
                    await sync.SyncAsync(customer, cancellationToken).ConfigureAwait(false);
                    await seats.SyncAsync(customer, cancellationToken).ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // One customer's failure must not keep the others from being repaired.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                failed++;
                LogFailed(logger, ex, customer.SubjectId);
            }

            db.StopTracking();
        }

        if (failed > 0)
        {
            throw new InvalidOperationException($"Reconciling {failed} of {customers.Count} billing customers failed.");
        }
    }

    private async Task<bool> IsDeletedAsync(BillingCustomer customer, CancellationToken cancellationToken) => customer.SubjectType switch
    {
        BillingSubjectType.User => await users.CreatedAtAsync(customer.SubjectId, cancellationToken).ConfigureAwait(false) is null,
        _ => !await db.Organizations.AnyAsync(o => o.Id == customer.SubjectId, cancellationToken).ConfigureAwait(false),
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Reconciling the subscriptions of {SubjectId} failed")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid subjectId);
}
