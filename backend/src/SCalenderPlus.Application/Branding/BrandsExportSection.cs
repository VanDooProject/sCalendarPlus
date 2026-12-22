using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Branding;

/// <summary><c>brands</c>: the user's own brands with their logos (base64); those of organizations belong to the organization.</summary>
internal sealed class BrandsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "brands";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var brands = await db.Brands.AsNoTracking().Where(b => b.OwnerUserId == user.UserId)
            .OrderBy(b => b.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = brands.Select(b => b.Id).ToList();
        var logos = await db.BrandLogos.AsNoTracking().Where(l => ids.Contains(l.BrandId))
            .ToDictionaryAsync(l => l.BrandId, cancellationToken).ConfigureAwait(false);
        return brands.Select(b => new
        {
            b.Id,
            b.Name,
            b.Color,
            Theme = b.Theme.ToString().ToLowerInvariant(),
            b.TransparentBackground,
            b.ImprintUrl,
            b.ReplyTo,
            Logo = logos.TryGetValue(b.Id, out var logo) ? new { logo.ContentType, logo.Content } : null,
            CreatedAt = b.CreatedAt.ToDateTimeOffset(),
            UpdatedAt = b.UpdatedAt.ToDateTimeOffset(),
        });
    }
}
