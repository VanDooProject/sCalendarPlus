using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Organizations;

namespace SCalenderPlus.Application.Administration;

/// <summary>An organization in the admin console.</summary>
public sealed record AdminOrganization(Guid Id, string Name, int MemberCount, int GroupCount, Instant CreatedAt);

/// <param name="Owners">Whom to contact, the longest-standing first.</param>
public sealed record AdminOrganizationDetails(AdminOrganization Organization, Plan Plan, IReadOnlyList<UserSummary> Owners);

/// <summary>Organizations for the admin console; the endpoints check that the caller is an admin.</summary>
public sealed class OrganizationAdministration(IAppDbContext db, IUserDirectory users, IEntitlementService entitlements)
{
    /// <summary>Newest organizations first; <paramref name="search"/> matches parts of the name.</summary>
    public async Task<Page<AdminOrganization>> SearchAsync(string? search, PageRequest page, CancellationToken cancellationToken = default)
    {
        var query = db.Organizations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL lower().
            var part = search.Trim().ToLower();
            query = query.Where(o => o.Name.ToLower().Contains(part));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (page.After is { } after)
        {
            query = query.Where(o => o.Id < after);
        }

        // Ids are UUIDv7: descending ids are the newest first.
        var items = await View(query.OrderByDescending(o => o.Id).Take(page.Limit + 1)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return page.ToPage(items, o => o.Id);
    }

    /// <exception cref="AppException"><c>not_found</c>.</exception>
    public async Task<AdminOrganizationDetails> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var organization = await View(db.Organizations.AsNoTracking().Where(o => o.Id == id)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "Organization not found.");
        var ownerIds = await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == id && m.Role == OrganizationRole.Owner)
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId).Select(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var profiles = await users.GetAsync(ownerIds, cancellationToken).ConfigureAwait(false);
        return new(
            organization,
            (await entitlements.GetAsync(id, cancellationToken).ConfigureAwait(false)).Plan,
            [.. ownerIds.Where(profiles.ContainsKey).Select(o => profiles[o])]);
    }

    private IQueryable<AdminOrganization> View(IQueryable<Organization> organizations) => organizations.Select(o => new AdminOrganization(
        o.Id, o.Name, db.OrganizationMembers.Count(m => m.OrganizationId == o.Id), db.Groups.Count(g => g.OrganizationId == o.Id), o.CreatedAt));
}
