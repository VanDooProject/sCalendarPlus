using System.ComponentModel.DataAnnotations;

namespace SCalendarPlus.Application.Configuration;

/// <summary>
/// White-label branding of server-rendered output (environment variables <c>Brand__*</c>): the product name in
/// emails (subjects, bodies, footers), the sender name and the authenticator-app issuer of 2FA. Per deployment,
/// no rebuild; the web app is branded separately through <c>/config.json</c>.
/// </summary>
public sealed class BrandOptions
{
    public const string SectionName = "Brand";
    public const string DefaultProductName = "sCalendarPlus";
    public const int ProductNameMaxLength = 100;

    /// <summary>The product name users see (<c>Brand__ProductName</c>); default <see cref="DefaultProductName"/>.</summary>
    [Required(ErrorMessage = "Brand:ProductName must not be empty.")]
    [StringLength(ProductNameMaxLength, ErrorMessage = "Brand:ProductName has at most 100 characters.")]
    public string ProductName { get; set; } = DefaultProductName;

    /// <summary>Optional support address (<c>Brand__SupportEmail</c>), shown in email footers; empty = none.</summary>
    [EmailAddress(ErrorMessage = "Brand:SupportEmail must be an email address.")]
    public string? SupportEmail { get; set; }

    /// <summary>
    /// Discreet messages (<c>Brand__DiscreetMessages</c>, default off): emails and notifications name no event, group or
    /// person, because they show up on lock screens and in shared inboxes (docs/product/editions.md §6.1).
    /// Everything that writes such texts has to respect it.
    /// </summary>
    public bool DiscreetMessages { get; set; }

    /// <summary>The first line of an email; without the name when messages are discreet.</summary>
    public string Greeting(string displayName, bool german) => (DiscreetMessages, german) switch
    {
        (true, true) => "Hallo,",
        (true, false) => "Hi,",
        (false, true) => $"Hallo {displayName},",
        (false, false) => $"Hi {displayName},",
    };

    /// <summary>Trims the values; an empty support address means none.</summary>
    internal void Normalize()
    {
        ProductName = ProductName?.Trim() ?? string.Empty;
        SupportEmail = string.IsNullOrWhiteSpace(SupportEmail) ? null : SupportEmail.Trim();
    }
}
