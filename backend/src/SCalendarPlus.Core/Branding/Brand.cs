using System.Globalization;
using System.Text.RegularExpressions;
using NodaTime;

namespace SCalendarPlus.Core.Branding;

/// <summary>Colors of a branded page (stored as <c>smallint</c>).</summary>
public enum BrandTheme : short
{
    /// <summary>As the visitor's device is set.</summary>
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>
/// A customer's own brand (<c>brands</c>, docs/architecture/booking.md): what guests see instead of the product's name
/// and logo on the booking pages that use it, and in their mails. It belongs to whoever pays, a user or an
/// organization, who can have several (an agency keeps one per client). It is shown only while its owner has the
/// add-on; it can be prepared without.
/// </summary>
public sealed partial class Brand
{
    public const int NameMaxLength = 60;
    public const int ColorLength = 7;
    public const int UrlMaxLength = 500;
    public const int EmailMaxLength = 254;

    /// <summary>Abuse limit where nothing else limits brands (self-host).</summary>
    public const int MaxPerOwner = 200;

    public Guid Id { get; set; }

    /// <summary>The user who pays; null when it belongs to an organization.</summary>
    public Guid? OwnerUserId { get; set; }

    public Guid? OrganizationId { get; set; }

    /// <summary>Whose plan and add-on it needs.</summary>
    public Guid SubjectId => OrganizationId ?? OwnerUserId!.Value;

    public string Name { get; set; } = string.Empty;

    /// <summary><c>#rrggbb</c>, lowercase; null: the product's color.</summary>
    public string? Color { get; set; }

    public BrandTheme Theme { get; set; }

    /// <summary>Embedded pages show the website's background instead of their own.</summary>
    public bool TransparentBackground { get; set; }

    /// <summary>Linked on the pages (http or https).</summary>
    public string? ImprintUrl { get; set; }

    /// <summary>Where answers to guests' mails go.</summary>
    public string? ReplyTo { get; set; }

    /// <summary>Hash of <see cref="BrandLogo.Content"/>, part of the logo's address; null without a logo.</summary>
    public string? LogoHash { get; set; }

    /// <summary>Tombstone (no FK).</summary>
    public Guid CreatedBy { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    public static bool IsValidColor(string? color) => color is not null && ColorPattern().IsMatch(color);

    /// <summary>Black or white, whichever reads better on <paramref name="color"/> (WCAG contrast, always at least 4.5).</summary>
    public static string TextOn(string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        double Channel(int start)
        {
            var value = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        var luminance = (0.2126 * Channel(1)) + (0.7152 * Channel(3)) + (0.0722 * Channel(5));
        return 1.05 / (luminance + 0.05) >= (luminance + 0.05) / 0.05 ? "#ffffff" : "#000000";
    }

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}

/// <summary>The logo of a brand (<c>brand_logos</c>).</summary>
public sealed class BrandLogo
{
    public Guid BrandId { get; set; }

    /// <summary><c>image/png</c> or <c>image/webp</c>, as found in <see cref="Content"/>.</summary>
    public string ContentType { get; set; } = string.Empty;

    public byte[] Content { get; set; } = [];
}
