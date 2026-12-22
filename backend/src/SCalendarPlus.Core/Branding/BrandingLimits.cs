namespace SCalendarPlus.Core.Branding;

/// <summary>What the add-on for own branding includes; null: unlimited.</summary>
/// <param name="Brands">Brands of a user or organization that guests see.</param>
/// <param name="PagesPerBrand">Booking pages that use the same brand.</param>
public sealed record BrandingLimits(int? Brands, int? PagesPerBrand);
