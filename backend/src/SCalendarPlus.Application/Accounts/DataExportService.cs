using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Users;

namespace SCalendarPlus.Application.Accounts;

/// <summary>A user's export without its content.</summary>
public sealed record DataExportState(DataExportStatus Status, Instant RequestedAt, Instant? CompletedAt, Instant? ExpiresAt, long? Size);

/// <summary>Payload of the export jobs.</summary>
public sealed record DataExportJob(Guid ExportId);

/// <summary>
/// The user side of the personal data export (GDPR Art. 15 and 20): request, state and download of one's own
/// export. <see cref="BuildDataExportJobHandler"/> builds it in the worker.
/// </summary>
public sealed class DataExportService(IAppDbContext db, IJobScheduler jobs, IAuditLog audit, IClock clock)
{
    public const string BuildJob = "data_export.build";
    public const string ExpireJob = "data_export.expire";
    public const int BuildAttempts = 3;

    /// <summary>The user's current export; null when there is none (never requested, or expired).</summary>
    public Task<DataExportState?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        return db.DataExports.AsNoTracking()
            .Where(e => e.UserId == userId && (e.ExpiresAt == null || e.ExpiresAt > now))
            .Select(e => new DataExportState(e.Status, e.RequestedAt, e.CompletedAt, e.ExpiresAt, e.Size))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Starts a new export that replaces a finished one; while one is pending, that one is returned.</summary>
    public Task<DataExportState> RequestAsync(Guid userId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(userId, ct).ConfigureAwait(false); // two clicks make one export
            var now = clock.Now();
            var current = await FindAsync(userId, ct).ConfigureAwait(false);
            if (current is { Status: DataExportStatus.Pending } && now - current.RequestedAt < DataExport.PendingTimeout)
            {
                return current;
            }

            await db.DataExports.Where(e => e.UserId == userId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            var export = new DataExport { Id = Guid.CreateVersion7(), UserId = userId, RequestedAt = now };
            db.DataExports.Add(export);
            jobs.Enqueue(BuildJob, new DataExportJob(export.Id), new EnqueueOptions(MaxAttempts: BuildAttempts));
            audit.Record(AccountAuditActions.DataExportRequested, AccountAuditActions.ResourceType, userId.ToString(), null, null, userId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new DataExportState(export.Status, export.RequestedAt, null, null, null);
        }, cancellationToken);

    /// <exception cref="AppException"><c>not_found</c> unless a finished, unexpired export exists.</exception>
    public async Task<(byte[] Content, Instant CompletedAt)> DownloadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var export = await db.DataExports.AsNoTracking()
            .SingleOrDefaultAsync(e => e.UserId == userId && e.Status == DataExportStatus.Ready && e.ExpiresAt > now, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "There is no finished export. Request a new one.");
        audit.Record(AccountAuditActions.DataExportDownloaded, AccountAuditActions.ResourceType, userId.ToString(), null, null, userId);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (export.Content!, export.CompletedAt!.Value);
    }
}

/// <summary>Worker: builds a requested export. Repeating it is harmless (only a pending export is written).</summary>
public sealed class BuildDataExportJobHandler(IAppDbContext db, DataExportBuilder builder, IJobScheduler jobs, IClock clock) : JobHandler<DataExportJob>
{
    public override string Type => DataExportService.BuildJob;

    protected override async Task HandleAsync(DataExportJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(context);
        var userId = await db.DataExports.AsNoTracking()
            .Where(e => e.Id == payload.ExportId && e.Status == DataExportStatus.Pending)
            .Select(e => (Guid?)e.UserId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (userId is null)
        {
            return; // replaced, already built, or the account is gone
        }

        byte[] content;
        try
        {
            content = await builder.BuildAsync(userId.Value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && context.Attempt >= context.MaxAttempts)
        {
            var failedAt = clock.Now();
            await db.DataExports.Where(e => e.Id == payload.ExportId && e.Status == DataExportStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, DataExportStatus.Failed).SetProperty(e => e.CompletedAt, failedAt), cancellationToken).ConfigureAwait(false);
            throw;
        }

        await db.InTransactionAsync(async ct =>
        {
            var now = clock.Now();
            var expiresAt = now + DataExport.Lifetime;
            var written = await db.DataExports.Where(e => e.Id == payload.ExportId && e.Status == DataExportStatus.Pending)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(e => e.Status, DataExportStatus.Ready)
                        .SetProperty(e => e.CompletedAt, now)
                        .SetProperty(e => e.ExpiresAt, expiresAt)
                        .SetProperty(e => e.Content, content)
                        .SetProperty(e => e.Size, content.LongLength),
                    ct).ConfigureAwait(false);
            if (written > 0)
            {
                jobs.Enqueue(DataExportService.ExpireJob, payload, new EnqueueOptions(RunAt: expiresAt));
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return written;
        }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Worker: deletes an export when its download period is over (unless a newer one replaced it).</summary>
public sealed class ExpireDataExportJobHandler(IAppDbContext db) : JobHandler<DataExportJob>
{
    public override string Type => DataExportService.ExpireJob;

    protected override Task HandleAsync(DataExportJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return db.DataExports.Where(e => e.Id == payload.ExportId).ExecuteDeleteAsync(cancellationToken);
    }
}
