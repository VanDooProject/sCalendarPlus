using System.Net;
using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.CalDav;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Webhooks;
using SCalenderPlus.Infrastructure.Auditing;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Identity;

internal sealed class AccountStore(AppDbContext db) : IAccountStore
{
    /// <summary>What replaces the address in other records' snapshots.</summary>
    public const string DeletedEmail = "[deleted]";

    public async Task<AccountRecord?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new AccountRecord(u.Id, u.Email!, u.DisplayName, u.Locale, u.TimeZone, u.DeletedAt))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task PseudonymiseAuditAsync(Guid userId, string email, IReadOnlyCollection<Guid> deletedResources, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        var events = db.Set<AuditEvent>();
        var id = userId.ToString();
        string[] resources = [.. deletedResources.Select(r => r.ToString())];
        await events.Where(e => (e.ResourceType == AccountAuditActions.ResourceType && e.ResourceId == id)
                || ((e.ResourceType == CalendarAuditActions.ResourceType || e.ResourceType == GroupAuditActions.ResourceType) && resources.Contains(e.ResourceId)))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Before, (string?)null).SetProperty(e => e.After, (string?)null), cancellationToken).ConfigureAwait(false);

        // Records of what only the account had (device names, the servers of connected calendar accounts and webhooks).
        await events.Where(e => e.ActorUserId == userId && (e.ResourceType == AppPasswordService.AuditResourceType || e.ResourceType == CalDavAuditActions.ResourceType || e.ResourceType == WebhookAuditActions.ResourceType))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Before, (string?)null).SetProperty(e => e.After, (string?)null), cancellationToken).ConfigureAwait(false);
        await events.Where(e => e.ActorUserId == userId || (e.ResourceType == AccountAuditActions.ResourceType && e.ResourceId == id))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Ip, (IPAddress?)null).SetProperty(e => e.UserAgent, (string?)null), cancellationToken).ConfigureAwait(false);

        // Snapshots of other resources that carry the address (an invite to it): only that member is replaced.
        var deleted = $"\"{DeletedEmail}\"";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE audit_events SET before = jsonb_set(before, '{{email}}', {deleted}::jsonb) WHERE lower(before->>'email') = lower({email})",
            cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE audit_events SET after = jsonb_set(after, '{{email}}', {deleted}::jsonb) WHERE lower(after->>'email') = lower({email})",
            cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync($"DELETE FROM group_invites WHERE lower(email) = lower({email})", cancellationToken).ConfigureAwait(false);
    }

    public Task ClearEventAuditAsync(Guid calendarId, CancellationToken cancellationToken = default)
    {
        var id = calendarId.ToString();
        return db.Database.ExecuteSqlAsync(
            $"""
            UPDATE audit_events SET before = NULL, after = NULL
            WHERE resource_type = {EventAuditActions.ResourceType}
              AND (resource_id IN (SELECT id::text FROM events WHERE calendar_id = {calendarId})
                OR before->>'calendarId' = {id} OR after->>'calendarId' = {id})
            """,
            cancellationToken);
    }

    public Task DeleteAsync(Guid userId, CancellationToken cancellationToken = default) =>
        db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync(cancellationToken);
}
