using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Billing;

namespace SCalendarPlus.Application.Billing;

/// <summary>
/// Ends all subscriptions of a deleted account or organization (<c>billing.cancel</c>, queued in the transaction that deletes it).
/// Runs as a job because the provider may be unreachable; if every attempt fails, the daily reconciliation cancels them.
/// </summary>
public sealed class BillingCancelJobHandler(IAppDbContext db, SubscriptionSync sync) : IJobHandler
{
    public const string JobType = "billing.cancel";

    public string Type => JobType;

    public async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var payload = context.GetPayload<BillingCancelPayload>();
        var customer = await db.BillingCustomers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SubjectType == payload.SubjectType && c.SubjectId == payload.SubjectId, cancellationToken)
            .ConfigureAwait(false);
        if (customer is not null)
        {
            await sync.CancelAllAsync(customer, cancellationToken).ConfigureAwait(false);
        }
    }
}

public sealed record BillingCancelPayload(BillingSubjectType SubjectType, Guid SubjectId);
