using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Erasures;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Infrastructure.Identity;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Retention;

/// <summary>What one run removed or reduced (rows).</summary>
public sealed record RetentionResult(int AuditAddresses, int AuditUserAgents, int AuditContents, int DeletedEvents, int Invites, int FailedJobs, int Sessions, int Erasures);

/// <summary>
/// Removes data whose period in <see cref="RetentionOptions"/> is over (docs/architecture/data-model.md §11). Every
/// statement handles a limited number of rows and commits on its own, so a run never holds locks for long, and an
/// interrupted run simply continues with the next one. Plain SQL: the rows are never loaded.
/// </summary>
public sealed partial class RetentionService(AppDbContext db, IOptions<RetentionOptions> options, IClock clock, ILogger<RetentionService> logger)
{
    private const int BatchSize = 1000;

    public async Task<RetentionResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var periods = options.Value;
        var result = new RetentionResult(
            await RunAsync(ClearAuditAddresses, cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.AuditUserAgentDays, ClearAuditUserAgents, cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.AuditContentDays, ClearAuditEventContents, cancellationToken).ConfigureAwait(false)
                + await RunAsync(periods.AuditContentDays, ClearAuditInviteAddresses, cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.DeletedEventDays, DeleteEvents, cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.InviteDays, DeleteInvites, cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.FailedJobDays, DeleteFailedJobs, cancellationToken).ConfigureAwait(false),
            await RunAsync(DeleteExpiredSessions(clock.GetCurrentInstant() - UserSessions.Lifetime), cancellationToken).ConfigureAwait(false),
            await RunAsync(periods.ErasureDays, DeleteErasures, cancellationToken).ConfigureAwait(false));
        LogDone(logger, result.AuditAddresses, result.AuditUserAgents, result.AuditContents, result.DeletedEvents, result.Invites, result.FailedJobs, result.Sessions, result.Erasures);
        return result;
    }

    /// <summary>Whatever their age: only releases before this rule stored addresses.</summary>
    private static FormattableString ClearAuditAddresses =>
        $"UPDATE audit_events SET ip = NULL WHERE id IN (SELECT id FROM audit_events WHERE ip IS NOT NULL LIMIT {BatchSize})";

    private static FormattableString ClearAuditUserAgents(Instant before) =>
        $"UPDATE audit_events SET user_agent = NULL WHERE id IN (SELECT id FROM audit_events WHERE at < {before} AND user_agent IS NOT NULL LIMIT {BatchSize})";

    /// <summary>
    /// Snapshots of events (title, description, location, …), decisions about imported ones (title) and accounts (email, name). Permission changes of events
    /// stay: they hold ids and levels only. New kinds of event entries are cleared unless they are added here.
    /// </summary>
    private static FormattableString ClearAuditEventContents(Instant before) =>
        $"""
        UPDATE audit_events SET before = NULL, after = NULL
        WHERE id IN (
            SELECT id FROM audit_events
            WHERE at < {before} AND (before IS NOT NULL OR after IS NOT NULL)
              AND (resource_type = {AccountAuditActions.ResourceType}
                OR (resource_type = {EventAuditActions.ResourceType} AND NOT starts_with(action, 'event.overrides.'))
                OR starts_with(action, {ImportAuditActions.EntryPrefix}))
            LIMIT {BatchSize})
        """;

    /// <summary>Addresses in other snapshots (invites); the rest of the snapshot stays.</summary>
    private static FormattableString ClearAuditInviteAddresses(Instant before) =>
        $"""
        UPDATE audit_events SET before = before - 'email', after = after - 'email'
        WHERE id IN (
            SELECT id FROM audit_events
            WHERE at < {before} AND (jsonb_exists(before, 'email') OR jsonb_exists(after, 'email'))
            LIMIT {BatchSize})
        """;

    /// <summary>Exceptions and overrides go with the event (cascade); its <c>calendar_changes</c> rows stay for sync clients.
    /// Events of a calendar subscription stay as long as the subscription: it would import a removed one again.</summary>
    private FormattableString DeleteEvents(Instant before) =>
        $"""
        WITH gone AS (
            DELETE FROM events WHERE id IN (SELECT id FROM events WHERE deleted_at < {before} AND ics_subscription_id IS NULL LIMIT {BatchSize}) RETURNING id)
        INSERT INTO erasures (kind, subject_id, erased_at) SELECT {ErasureKinds.Event}, id, {clock.GetCurrentInstant()} FROM gone
        ON CONFLICT (kind, subject_id) DO UPDATE SET erased_at = excluded.erased_at
        """;

    private static FormattableString DeleteErasures(Instant before) =>
        $"DELETE FROM erasures WHERE (kind, subject_id) IN (SELECT kind, subject_id FROM erasures WHERE erased_at < {before} LIMIT {BatchSize})";

    /// <summary>Used-up invites have no date of their own: they go by their expiry (at most 30 days after creation).</summary>
    private static FormattableString DeleteInvites(Instant before) =>
        $"DELETE FROM group_invites WHERE id IN (SELECT id FROM group_invites WHERE revoked_at < {before} OR expires_at < {before} LIMIT {BatchSize})";

    private static FormattableString DeleteFailedJobs(Instant before) =>
        $"DELETE FROM jobs WHERE id IN (SELECT id FROM jobs WHERE dead_at < {before} LIMIT {BatchSize})";

    /// <summary>Sign-ins whose cookie is no longer accepted; without a setting, since the period is the session's lifetime.</summary>
    private static FormattableString DeleteExpiredSessions(Instant before) =>
        $"DELETE FROM user_sessions WHERE id IN (SELECT id FROM user_sessions WHERE last_seen_at <= {before} LIMIT {BatchSize})";

    private Task<int> RunAsync(int days, Func<Instant, FormattableString> statement, CancellationToken cancellationToken) =>
        days == 0 ? Task.FromResult(0) : RunAsync(statement(clock.GetCurrentInstant() - Duration.FromDays(days)), cancellationToken);

    private async Task<int> RunAsync(FormattableString sql, CancellationToken cancellationToken)
    {
        var total = 0;
        int affected;
        do
        {
            affected = await db.Database.ExecuteSqlAsync(sql, cancellationToken).ConfigureAwait(false);
            total += affected;
        }
        while (affected == BatchSize);

        return total;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Retention: {AuditAddresses} audit addresses, {AuditUserAgents} user agents and {AuditContents} audit contents cleared; {DeletedEvents} events, {Invites} invites, {FailedJobs} failed jobs, {Sessions} expired sessions and {Erasures} erasure records deleted")]
    private static partial void LogDone(ILogger logger, int auditAddresses, int auditUserAgents, int auditContents, int deletedEvents, int invites, int failedJobs, int sessions, int erasures);
}

/// <summary>The daily run (<see cref="RecurringJob"/>); without payload.</summary>
internal sealed class RetentionJobHandler(RetentionService retention) : IJobHandler
{
    public const string JobType = "retention.trim";

    public string Type => JobType;

    public Task HandleAsync(JobContext context, CancellationToken cancellationToken) => retention.RunAsync(cancellationToken);
}
