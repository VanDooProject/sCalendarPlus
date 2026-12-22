using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Application.Administration;

/// <summary>What an account owns: numbers only. The console never shows calendar or event contents.</summary>
public sealed record AdminUserDetails(AdminUser User, Plan Plan, int Calendars, int OwnedGroups, int Memberships, int ActiveShareLinks);

public sealed record AdminOverview(int Users, int NewUsers, int SuspendedUsers, int OpenAbuseReports);

/// <summary>Use cases of the admin console; the endpoints check that the caller is an admin.</summary>
public sealed class AdminService(
    IAppDbContext db,
    IUserAdministration users,
    IEntitlementService entitlements,
    IAuditLog audit,
    IClock clock)
{
    public const int ReasonMaxLength = 500;
    private static readonly Duration _newUserPeriod = Duration.FromDays(7);

    public async Task<AdminOverview> OverviewAsync(CancellationToken cancellationToken = default)
    {
        var (total, created, suspended) = await users.CountAsync(clock.Now() - _newUserPeriod, cancellationToken).ConfigureAwait(false);
        var open = await db.AbuseReports.CountAsync(r => r.ResolvedAt == null, cancellationToken).ConfigureAwait(false);
        return new AdminOverview(total, created, suspended, open);
    }

    public async Task<AdminUserDetails> GetUserAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        var now = clock.Now();
        return new AdminUserDetails(
            user,
            (await entitlements.GetAsync(id, cancellationToken).ConfigureAwait(false)).Plan,
            await db.Calendars.CountAsync(c => c.OwnerUserId == id, cancellationToken).ConfigureAwait(false),
            await db.Groups.CountAsync(g => g.OwnerUserId == id, cancellationToken).ConfigureAwait(false),
            await db.GroupMembers.CountAsync(m => m.UserId == id, cancellationToken).ConfigureAwait(false),
            await db.ShareLinks.CountAsync(l => l.CreatedBy == id && l.RevokedAt == null && (l.ExpiresAt == null || l.ExpiresAt > now), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Suspends an account: no sign-in, sessions end within a minute, its feeds, share links and booking pages
    /// answer 404. Its data stays, and so does what others see of it inside the app. Admins cannot be suspended (409).
    /// </summary>
    public async Task<AdminUser> SuspendAsync(Guid id, string reason, CancellationToken cancellationToken = default)
    {
        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > ReasonMaxLength)
        {
            throw Validation.Failed("reason", $"Give a reason of at most {ReasonMaxLength} characters.");
        }

        return await ChangeAsync(id, trimmed, cancellationToken).ConfigureAwait(false);
    }

    public Task<AdminUser> UnsuspendAsync(Guid id, CancellationToken cancellationToken = default) => ChangeAsync(id, null, cancellationToken);

    private async Task<AdminUser> ChangeAsync(Guid id, string? reason, CancellationToken cancellationToken) =>
        await db.InTransactionAsync(async ct =>
        {
            var before = await FindAsync(id, ct).ConfigureAwait(false);
            if (reason is not null && before.IsAdmin)
            {
                throw new AppException(ErrorCodes.Conflict, "Admins can't be suspended. Take the admin role away on the server first.");
            }

            if ((before.SuspendedAt is null) == (reason is null))
            {
                return before; // already in that state; a repeated suspension keeps its date and reason
            }

            await users.SetSuspensionAsync(id, reason, ct).ConfigureAwait(false);
            audit.Record(
                reason is null ? AccountAuditActions.Unsuspended : AccountAuditActions.Suspended,
                AccountAuditActions.ResourceType,
                id.ToString(),
                new { Suspended = reason is null },
                new { Suspended = reason is not null, Reason = reason },
                id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return await FindAsync(id, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    private async Task<AdminUser> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await users.FindAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new AppException(ErrorCodes.NotFound, "User not found.");
}
