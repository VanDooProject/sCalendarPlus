using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Infrastructure.Identity;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Administration;

internal sealed class UserAdministration(AppDbContext db, IClock clock) : IUserAdministration
{
    private static readonly Expression<Func<AppUser, AdminUser>> _view = u => new AdminUser(
        u.Id, u.Email!, u.EmailConfirmed, u.DisplayName, u.TwoFactorEnabled, u.IsAdmin, u.CreatedAt, u.SuspendedAt, u.SuspensionReason);

    public async Task<Page<AdminUser>> SearchAsync(string? search, bool suspendedOnly, PageRequest page, CancellationToken cancellationToken = default)
    {
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal) + "%";
            query = query.Where(u => EF.Functions.ILike(u.Email!, pattern, @"\") || EF.Functions.ILike(u.DisplayName, pattern, @"\"));
        }

        if (suspendedOnly)
        {
            query = query.Where(u => u.SuspendedAt != null);
        }

        if (page.After is { } after)
        {
            query = query.Where(u => u.Id < after);
        }

        // Ids are UUIDv7: descending ids are the newest accounts first.
        var items = await query.OrderByDescending(u => u.Id).Take(page.Limit + 1).Select(_view).ToListAsync(cancellationToken).ConfigureAwait(false);
        return page.ToPage(items, u => u.Id);
    }

    public Task<AdminUser?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Users.AsNoTracking().Where(u => u.Id == id).Select(_view).SingleOrDefaultAsync(cancellationToken);

    public async Task SetSuspensionAsync(Guid id, string? reason, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.SingleAsync(u => u.Id == id, cancellationToken).ConfigureAwait(false);
        var now = clock.GetCurrentInstant();
        user.SuspendedAt = reason is null ? null : now;
        user.SuspensionReason = reason;
        user.UpdatedAt = now;
        if (reason is not null)
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        user.ConcurrencyStamp = Guid.NewGuid().ToString();
    }

    public async Task<(int Total, int New, int Suspended)> CountAsync(Instant since, CancellationToken cancellationToken = default)
    {
        var counts = await db.Users.GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), New = g.Count(u => u.CreatedAt >= since), Suspended = g.Count(u => u.SuspendedAt != null) })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return counts is null ? (0, 0, 0) : (counts.Total, counts.New, counts.Suspended);
    }
}
