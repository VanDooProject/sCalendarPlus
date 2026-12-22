using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Organizations;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.Organizations;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Branding;

/// <summary>All settings of a brand but its logo (create and full replace).</summary>
public sealed record BrandSettings(string Name, string? Color, BrandTheme Theme, bool TransparentBackground, string? ImprintUrl, string? ReplyTo);

/// <summary>Brands with what their owner's plan makes of them.</summary>
/// <param name="Pages">How many booking pages use a brand; brands without are missing.</param>
public sealed record BrandList(IReadOnlyList<Brand> Brands, BrandingEntitlement Entitlement, IReadOnlyDictionary<Guid, int> Pages);

/// <summary>
/// Customers' own brands (<see cref="Brand"/>). A user's are theirs alone, an organization's belong to its admins
/// and owners; everyone else gets 404. Managers of a calendar may use the brands of whoever pays for it. Nothing
/// here needs the add-on: without it brands can be prepared, but guests do not see them (<see cref="PageBranding"/>).
/// </summary>
public sealed class BrandService(
    IAppDbContext db,
    OrganizationService organizations,
    CalendarAccessLoader calendars,
    IEntitlementService entitlements,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>The actor's own brands, or those of an organization.</summary>
    public async Task<BrandList> ListAsync(Guid actorId, Guid? organizationId, CancellationToken cancellationToken = default)
    {
        if (organizationId is { } id)
        {
            await organizations.RequireAsync(actorId, id, OrganizationAction.ManageBrands, cancellationToken).ConfigureAwait(false);
        }

        return await ListAsync(PlanSubject.User(organizationId ?? actorId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The brands that booking pages of a calendar can use: those of whoever pays for it (managers of the calendar).</summary>
    public async Task<BrandList> ForCalendarAsync(Guid actorId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        var calendar = (await calendars.RequireAsync(actorId, calendarId, CalendarAction.ManageSharing, cancellationToken: cancellationToken).ConfigureAwait(false)).Calendar;
        return await ListAsync(await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    public Task<Brand> GetAsync(Guid actorId, Guid brandId, CancellationToken cancellationToken = default) =>
        LoadAsync(actorId, brandId, db.Brands.AsNoTracking(), cancellationToken);

    public async Task<Brand> CreateAsync(Guid actorId, Guid? organizationId, BrandSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (organizationId is { } id)
        {
            await organizations.RequireAsync(actorId, id, OrganizationAction.ManageBrands, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.Now();
        var brand = new Brand
        {
            Id = Guid.CreateVersion7(),
            OwnerUserId = organizationId is null ? actorId : null,
            OrganizationId = organizationId,
            CreatedBy = actorId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Apply(brand, settings);
        return await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(brand.SubjectId, ct).ConfigureAwait(false);
            var limits = (await entitlements.GetBrandingAsync(PlanSubject.User(brand.SubjectId), ct).ConfigureAwait(false)).Limits;
            var max = limits.Brands ?? Brand.MaxPerOwner;
            if (await OwnedBy(brand.SubjectId).CountAsync(ct).ConfigureAwait(false) >= max)
            {
                throw new AppException(ErrorCodes.Conflict, $"Own branding includes {max} brand(s) here.");
            }

            db.Brands.Add(brand);
            Record(BrandAuditActions.Created, brand, null, State(brand));
            await SaveAsync(ct).ConfigureAwait(false);
            return brand;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <param name="precondition">Checks If-Match against the current state, after authorization.</param>
    public Task<Brand> UpdateAsync(Guid actorId, Guid brandId, BrandSettings settings, Action<Brand> precondition, CancellationToken cancellationToken = default) =>
        ChangeAsync(actorId, brandId, precondition, brand =>
        {
            Apply(brand, settings);
            return Task.CompletedTask;
        }, cancellationToken);

    /// <summary>Deletes a brand; booking pages that used it look like those without.</summary>
    public async Task DeleteAsync(Guid actorId, Guid brandId, Action<Brand> precondition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(precondition);
        var brand = await LoadAsync(actorId, brandId, db.Brands, cancellationToken).ConfigureAwait(false);
        precondition(brand);
        db.Brands.Remove(brand);
        Record(BrandAuditActions.Deleted, brand, State(brand), null);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <exception cref="AppException"><c>validation_failed</c> (<c>logo</c>), <c>payload_too_large</c>.</exception>
    public Task<Brand> SetLogoAsync(Guid actorId, Guid brandId, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ChangeAsync(actorId, brandId, _ => { }, async brand =>
        {
            if (content.Length > LogoImage.MaxBytes)
            {
                throw new AppException(ErrorCodes.PayloadTooLarge, $"The logo can have at most {LogoImage.MaxBytes / 1024} KB.");
            }

            if (LogoImage.Read(content) is not { } image)
            {
                throw Validation.Failed("logo", "Use a PNG or WebP image.");
            }

            if (Math.Max(image.Width, image.Height) > LogoImage.MaxSide)
            {
                throw Validation.Failed("logo", $"The logo can be at most {LogoImage.MaxSide} pixels wide and high.");
            }

            var logo = await db.BrandLogos.SingleOrDefaultAsync(l => l.BrandId == brandId, cancellationToken).ConfigureAwait(false);
            if (logo is null)
            {
                logo = new BrandLogo { BrandId = brandId };
                db.BrandLogos.Add(logo);
            }

            logo.Content = content;
            logo.ContentType = image.ContentType;
            brand.LogoHash = Convert.ToHexStringLower(SHA256.HashData(content))[..16];
        }, cancellationToken);
    }

    public Task<Brand> RemoveLogoAsync(Guid actorId, Guid brandId, CancellationToken cancellationToken = default) =>
        ChangeAsync(actorId, brandId, _ => { }, async brand =>
        {
            db.BrandLogos.RemoveRange(await db.BrandLogos.Where(l => l.BrandId == brandId).ToListAsync(cancellationToken).ConfigureAwait(false));
            brand.LogoHash = null;
        }, cancellationToken);

    /// <summary>The logo for everyone who sees a branded page; only at its current address, so it can be cached forever.</summary>
    public async Task<BrandLogo> PublicLogoAsync(Guid brandId, string hash, CancellationToken cancellationToken = default) =>
        await db.BrandLogos.AsNoTracking().SingleOrDefaultAsync(l => l.BrandId == brandId && db.Brands.Any(b => b.Id == brandId && b.LogoHash == hash), cancellationToken).ConfigureAwait(false)
        ?? throw BrandErrors.NotFound();

    private IQueryable<Brand> OwnedBy(Guid subjectId) => db.Brands.Where(b => b.OwnerUserId == subjectId || b.OrganizationId == subjectId);

    private async Task<BrandList> ListAsync(PlanSubject subject, CancellationToken cancellationToken)
    {
        var brands = await OwnedBy(subject.BillingOwnerId).AsNoTracking().OrderBy(b => b.Name).ThenBy(b => b.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = brands.Select(b => b.Id).ToList();
        return new(
            brands,
            await entitlements.GetBrandingAsync(subject, cancellationToken).ConfigureAwait(false),
            await db.BookingPages.Where(p => p.BrandId != null && ids.Contains(p.BrandId.Value))
                .GroupBy(p => p.BrandId!.Value).ToDictionaryAsync(g => g.Key, g => g.Count(), cancellationToken).ConfigureAwait(false));
    }

    private async Task<Brand> LoadAsync(Guid actorId, Guid brandId, IQueryable<Brand> brands, CancellationToken cancellationToken)
    {
        var brand = await brands.SingleOrDefaultAsync(b => b.Id == brandId, cancellationToken).ConfigureAwait(false) ?? throw BrandErrors.NotFound();
        if (brand.OrganizationId is { } organizationId)
        {
            try
            {
                await organizations.RequireAsync(actorId, organizationId, OrganizationAction.ManageBrands, cancellationToken).ConfigureAwait(false);
            }
            catch (AppException e) when (e.Code == ErrorCodes.NotFound)
            {
                throw BrandErrors.NotFound(); // same answer as for unknown brands
            }
        }
        else if (brand.OwnerUserId != actorId)
        {
            throw BrandErrors.NotFound();
        }

        return brand;
    }

    private async Task<Brand> ChangeAsync(Guid actorId, Guid brandId, Action<Brand> precondition, Func<Brand, Task> change, CancellationToken cancellationToken)
    {
        var brand = await LoadAsync(actorId, brandId, db.Brands, cancellationToken).ConfigureAwait(false);
        precondition(brand);
        var before = State(brand);
        await change(brand).ConfigureAwait(false);
        brand.UpdatedAt = clock.Now();
        Record(BrandAuditActions.Updated, brand, before, State(brand));
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return brand;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            throw BrandErrors.Changed(); // row version, a logo uploaded twice at once, or the owner is gone
        }
    }

    private void Record(string action, Brand brand, object? before, object? after) =>
        audit.Record(action, BrandAuditActions.ResourceType, brand.Id.ToString(), before, after, brand.SubjectId);

    private static object State(Brand b) => new { b.Name, b.Color, Theme = b.Theme.ToString(), b.TransparentBackground, b.ImprintUrl, b.ReplyTo, b.LogoHash };

    private static void Apply(Brand brand, BrandSettings s)
    {
        brand.Name = EventService.Optional(s.Name ?? string.Empty, Brand.NameMaxLength, "name") is { } name && !name.Any(char.IsControl)
            ? name
            : throw Validation.Failed("name", $"Give the brand a name of up to {Brand.NameMaxLength} characters.");
        brand.Color = string.IsNullOrWhiteSpace(s.Color) ? null
            : Brand.IsValidColor(s.Color.Trim()) ? s.Color.Trim().ToLowerInvariant()
            : throw Validation.Failed("color", "Use a color like #1a73e8.");
        brand.Theme = s.Theme;
        brand.TransparentBackground = s.TransparentBackground;
        brand.ImprintUrl = EventService.Optional(s.ImprintUrl ?? string.Empty, Brand.UrlMaxLength, "imprintUrl") is not { } url ? null
            : Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? url
            : throw Validation.Failed("imprintUrl", "Use a full address starting with https://.");
        brand.ReplyTo = EventService.Optional(s.ReplyTo ?? string.Empty, Brand.EmailMaxLength, "replyTo") is not { } email ? null
            : new EmailAddressAttribute().IsValid(email) && !email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ',' or ';' or '<' or '>') ? email
            : throw Validation.Failed("replyTo", "Use an email address like hello@example.com.");
    }
}

internal static class BrandErrors
{
    public static AppException NotFound() => new(ErrorCodes.NotFound, "Brand not found.");

    public static AppException Changed() => new(ErrorCodes.PreconditionFailed, "The brand was changed meanwhile. Reload it and try again.");
}

/// <summary>Audit actions of brands (the subject is their owner).</summary>
public static class BrandAuditActions
{
    public const string ResourceType = "brand";

    public const string Created = "brand.created";
    public const string Updated = "brand.updated";
    public const string Deleted = "brand.deleted";
}
