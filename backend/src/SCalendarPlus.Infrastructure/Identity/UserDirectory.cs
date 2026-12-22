using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Identity;

internal sealed class UserDirectory(AppDbContext db) : IUserDirectory
{
    public async Task<IReadOnlyDictionary<Guid, UserSummary>> GetAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, UserSummary>();
        }

        var idList = ids.Distinct().ToList();
        return await db.Users.AsNoTracking()
            .Where(u => idList.Contains(u.Id))
            .Select(u => new UserSummary(u.Id, u.Email!, u.DisplayName, u.Locale, u.EmailConfirmed, u.TimeZone, u.SuspendedAt != null || u.DeletedAt != null, u.TimeFormat))
            .ToDictionaryAsync(u => u.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<UserSummary?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeEmail(email);
        return await db.Users.AsNoTracking()
            .Where(u => u.NormalizedEmail == normalized)
            .Select(u => new UserSummary(u.Id, u.Email!, u.DisplayName, u.Locale, u.EmailConfirmed, u.TimeZone, u.SuspendedAt != null || u.DeletedAt != null, u.TimeFormat))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Instant?> CreatedAtAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => (Instant?)u.CreatedAt)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<FeedOwner?> FeedOwnerAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new FeedOwner(u.Id, u.Locale, u.TimeZone, u.AclVersion, u.DeletedAt != null, u.SuspendedAt != null))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> AnySuspendedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        db.Users.AnyAsync(u => ids.Contains(u.Id) && u.SuspendedAt != null, cancellationToken);

    /// <summary>Same as Identity's <c>UpperInvariantLookupNormalizer</c> (the user manager's default).</summary>
    public string NormalizeEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().Normalize().ToUpperInvariant();
    }

    public async Task BumpAclVersionAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        var idList = ids.Distinct().ToList();
        await db.Users.Where(u => idList.Contains(u.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.AclVersion, x => x.AclVersion + 1), cancellationToken).ConfigureAwait(false);
    }
}
