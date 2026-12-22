using System.ComponentModel.DataAnnotations;
using SCalendarPlus.Application.Branding;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.Branding;

namespace SCalendarPlus.Api.Branding;

/// <summary>A brand as its owner sees it.</summary>
/// <param name="OrganizationId">The organization it belongs to; null: it is the caller's own.</param>
/// <param name="Color"><c>#rrggbb</c>; null: the product's color.</param>
/// <param name="Theme"><c>system</c> (as the visitor's device is set), <c>light</c> or <c>dark</c>.</param>
/// <param name="TransparentBackground">Embedded pages show the website's background.</param>
/// <param name="ReplyTo">Where answers to guests' mails go.</param>
/// <param name="LogoUrl">Path of the logo on this server; null without one.</param>
public sealed record BrandResponse(
    Guid Id,
    Guid? OrganizationId,
    string Name,
    string? Color,
    string Theme,
    bool TransparentBackground,
    string? ImprintUrl,
    string? ReplyTo,
    string? LogoUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static BrandResponse From(Brand brand)
    {
        ArgumentNullException.ThrowIfNull(brand);
        return new(
            brand.Id,
            brand.OrganizationId,
            brand.Name,
            brand.Color,
            BrandThemes.Format(brand.Theme),
            brand.TransparentBackground,
            brand.ImprintUrl,
            brand.ReplyTo,
            BrandEndpoints.LogoPath(brand),
            brand.CreatedAt.ToDateTimeOffset(),
            brand.UpdatedAt.ToDateTimeOffset());
    }
}

/// <param name="Active">Guests see these brands: the owner's plan includes own branding. Otherwise they are only stored.</param>
/// <param name="MaxBrands">How many brands own branding includes here, or would; null: unlimited.</param>
/// <param name="MaxPagesPerBrand">How many booking pages can use the same brand; null: unlimited.</param>
/// <param name="PagesByBrand">Booking pages per brand id; brands without are missing.</param>
public sealed record BrandListResponse(IReadOnlyList<BrandResponse> Items, bool Active, int? MaxBrands, int? MaxPagesPerBrand, IReadOnlyDictionary<Guid, int> PagesByBrand)
{
    public static BrandListResponse From(BrandList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new([.. list.Brands.Select(BrandResponse.From)], list.Entitlement.OwnBrand, list.Entitlement.Limits.Brands, list.Entitlement.Limits.PagesPerBrand, list.Pages);
    }
}

/// <summary>A brand as guests get it with a booking page.</summary>
/// <param name="Color"><c>#rrggbb</c>; null: the product's color.</param>
/// <param name="Theme"><c>system</c>, <c>light</c> or <c>dark</c>.</param>
/// <param name="LogoUrl">Path of the logo on this server.</param>
public sealed record PublicBrandResponse(string Name, string? LogoUrl, string? Color, string Theme, bool TransparentBackground, string? ImprintUrl)
{
    public static PublicBrandResponse? From(Brand? brand) =>
        brand is null ? null : new(brand.Name, BrandEndpoints.LogoPath(brand), brand.Color, BrandThemes.Format(brand.Theme), brand.TransparentBackground, brand.ImprintUrl);
}

/// <summary>All settings of a brand but its logo; members left out get their default.</summary>
public class SaveBrandRequest
{
    /// <summary>1–60 characters; shown to guests.</summary>
    [Required]
    public string Name { get; init; } = string.Empty;

    /// <summary><c>#rrggbb</c>. Pages take its hue and choose shades that stay readable.</summary>
    public string? Color { get; init; }

    /// <summary><c>system</c> (default), <c>light</c> or <c>dark</c>.</summary>
    public string? Theme { get; init; }

    /// <summary>Embedded pages show the website's background; default false.</summary>
    public bool? TransparentBackground { get; init; }

    /// <summary>Linked on the pages (http or https).</summary>
    public string? ImprintUrl { get; init; }

    /// <summary>Where answers to guests' mails go, also named in them.</summary>
    public string? ReplyTo { get; init; }

    internal BrandSettings Parse() => new(Name, Color, BrandThemes.Parse(Theme), TransparentBackground ?? false, ImprintUrl, ReplyTo);
}

public sealed class CreateBrandRequest : SaveBrandRequest
{
    /// <summary>For this organization (admins and owners); default: the caller's own.</summary>
    public Guid? OrganizationId { get; init; }
}

internal static class BrandThemes
{
    public static string Format(BrandTheme theme) => theme.ToString().ToLowerInvariant();

    public static BrandTheme Parse(string? value) => value switch
    {
        null or "system" => BrandTheme.System,
        "light" => BrandTheme.Light,
        "dark" => BrandTheme.Dark,
        _ => throw Validation.Failed("theme", "Use system, light or dark."),
    };
}
