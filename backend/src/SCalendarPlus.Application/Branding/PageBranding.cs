using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Branding;

namespace SCalendarPlus.Application.Branding;

/// <summary>How a booking page presents itself to guests.</summary>
/// <param name="Brand">The customer's brand; null: the product's.</param>
/// <param name="PoweredBy">Name the product on the page.</param>
public sealed record PageLook(Brand? Brand, bool PoweredBy);

/// <summary>
/// Decides what guests see. Checked on every request, so a brand appears and disappears with the add-on and nothing
/// has to be switched when it ends.
/// </summary>
public sealed class PageBranding(IAppDbContext db, IEntitlementService entitlements)
{
    public async Task<PageLook> OfAsync(BookingPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, cancellationToken).ConfigureAwait(false);
        var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var entitlement = await entitlements.GetBrandingAsync(subject, cancellationToken).ConfigureAwait(false);
        var brand = entitlement.OwnBrand && page.BrandId is { } brandId
            ? await db.Brands.AsNoTracking().SingleOrDefaultAsync(b => b.Id == brandId, cancellationToken).ConfigureAwait(false)
            : null;

        // The calendar may have moved to someone else since the brand was chosen.
        var shown = brand is not null && brand.SubjectId == subject.BillingOwnerId
            && await IsIncludedAsync(brand, page, entitlement.Limits, cancellationToken).ConfigureAwait(false);
        return new(shown ? brand : null, entitlement.PoweredBy);
    }

    /// <summary>After a change to a smaller size the oldest brands and pages keep it. Nothing exceeds the size otherwise.</summary>
    private async Task<bool> IsIncludedAsync(Brand brand, BookingPage page, BrandingLimits limits, CancellationToken cancellationToken) =>
        (limits.Brands is not { } brands
            || await db.Brands.CountAsync(b => (b.OwnerUserId == brand.SubjectId || b.OrganizationId == brand.SubjectId) && b.Id < brand.Id, cancellationToken).ConfigureAwait(false) < brands)
        && (limits.PagesPerBrand is not { } pages
            || await db.BookingPages.CountAsync(p => p.BrandId == brand.Id && p.Id < page.Id, cancellationToken).ConfigureAwait(false) < pages);
}
