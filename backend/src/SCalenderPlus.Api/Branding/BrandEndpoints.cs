using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Branding;
using SCalenderPlus.Core.Branding;

namespace SCalenderPlus.Api.Branding;

/// <summary>
/// <c>/api/v1/brands</c>: customers' own brands for their booking pages (<see cref="BrandService"/>), and the public
/// address of their logos.
/// </summary>
internal static class BrandEndpoints
{
    public const string Tag = "Brands";
    private const string ETagSource = "GET /api/v1/brands/{id}";

    public static RouteGroupBuilder MapBrandEndpoints(this RouteGroupBuilder v1)
    {
        var brands = v1.MapGroup("/brands").WithTags(Tag);
        brands.MapGet(string.Empty, ListAsync).WithName("ListBrands")
            .WithSummary("My brands, or those of an organization (not paged)")
            .WithDescription("organizationId: the organization's (admins and owners). active: guests see them, because the plan of their owner includes own branding.");
        brands.MapPost(string.Empty, CreateAsync).WithName("CreateBrand")
            .WithSummary("Create a brand")
            .WithDescription("Possible on every plan; guests see it only with own branding. 409 conflict: more than own branding includes (maxBrands of the list).");
        brands.MapGet("/{id:guid}", GetAsync).WithName("GetBrand")
            .WithSummary("A brand (with ETag)");
        brands.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateBrand")
            .WithSummary("Replace the settings of a brand (requires If-Match)")
            .WithDescription("A full replace: members left out get their default. The logo stays.");
        brands.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteBrand")
            .WithSummary("Delete a brand (requires If-Match)")
            .WithDescription("Booking pages that used it stay and look like those without a brand.");
        brands.MapPut("/{id:guid}/logo", SetLogoAsync).WithName("SetBrandLogo")
            .Accepts<IFormFile>(LogoImage.Png, LogoImage.WebP)
            .WithMetadata(new RequestSizeLimitAttribute(LogoImage.MaxBytes + 1024))
            .WithSummary("Upload the logo (the image itself as the body)")
            .WithDescription("PNG or WebP, at most 256 KB and 2000 pixels wide and high. Anything else: 400 validation_failed with errors.logo, or 413.");
        brands.MapDelete("/{id:guid}/logo", RemoveLogoAsync).WithName("DeleteBrandLogo")
            .WithSummary("Remove the logo");

        v1.MapGet("/calendars/{id:guid}/brands", ForCalendarAsync).WithTags(Tag).WithName("ListCalendarBrands")
            .WithSummary("Brands that booking pages of a calendar can use (manage)")
            .WithDescription("Those of whoever pays for the calendar: its owner, or the billing owner or organization of its group.");
        v1.MapGet("/public/brand-logos/{id:guid}/{hash}", LogoAsync).WithTags(Tag).WithName("GetBrandLogo").AllowAnonymous().RequireRateLimiting(RateLimitingSetup.BookingRead)
            .Produces(StatusCodes.Status200OK, contentType: LogoImage.Png, additionalContentTypes: LogoImage.WebP)
            .WithSummary("A logo, at the address given as logoUrl (no sign-in)");
        return v1;
    }

    public static string? LogoPath(Brand brand) => brand.LogoHash is { } hash ? $"{ApiV1.BasePath}/public/brand-logos/{brand.Id}/{hash}" : null;

    private static async Task<Ok<BrandListResponse>> ListAsync([FromQuery] Guid? organizationId, ClaimsPrincipal principal, BrandService brands, CancellationToken cancellationToken) =>
        TypedResults.Ok(BrandListResponse.From(await brands.ListAsync(principal.UserId(), organizationId, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<BrandListResponse>> ForCalendarAsync(Guid id, ClaimsPrincipal principal, BrandService brands, CancellationToken cancellationToken) =>
        TypedResults.Ok(BrandListResponse.From(await brands.ForCalendarAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false)));

    private static async Task<Created<BrandResponse>> CreateAsync(CreateBrandRequest request, ClaimsPrincipal principal, BrandService brands, HttpResponse response, CancellationToken cancellationToken)
    {
        var brand = WithETag(await brands.CreateAsync(principal.UserId(), request.OrganizationId, request.Parse(), cancellationToken).ConfigureAwait(false), response);
        return TypedResults.Created($"{ApiV1.BasePath}/brands/{brand.Id}", brand);
    }

    private static async Task<Ok<BrandResponse>> GetAsync(Guid id, ClaimsPrincipal principal, BrandService brands, HttpResponse response, CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(await brands.GetAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false), response));

    private static async Task<Ok<BrandResponse>> UpdateAsync(Guid id, SaveBrandRequest request, [FromHeader(Name = "If-Match")] string? ifMatch, ClaimsPrincipal principal, BrandService brands, HttpResponse response, CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(await brands.UpdateAsync(principal.UserId(), id, request.Parse(), Precondition(ifMatch), cancellationToken).ConfigureAwait(false), response));

    private static async Task<NoContent> DeleteAsync(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, ClaimsPrincipal principal, BrandService brands, CancellationToken cancellationToken)
    {
        await brands.DeleteAsync(principal.UserId(), id, Precondition(ifMatch), cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<BrandResponse>> SetLogoAsync(Guid id, HttpRequest request, ClaimsPrincipal principal, BrandService brands, HttpResponse response, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        await request.Body.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(WithETag(await brands.SetLogoAsync(principal.UserId(), id, content.ToArray(), cancellationToken).ConfigureAwait(false), response));
    }

    private static async Task<Ok<BrandResponse>> RemoveLogoAsync(Guid id, ClaimsPrincipal principal, BrandService brands, HttpResponse response, CancellationToken cancellationToken) =>
        TypedResults.Ok(WithETag(await brands.RemoveLogoAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false), response));

    private static async Task<FileContentHttpResult> LogoAsync(Guid id, string hash, BrandService brands, HttpResponse response, CancellationToken cancellationToken)
    {
        var logo = await brands.PublicLogoAsync(id, hash, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "public, max-age=31536000, immutable";
        response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(logo.Content, logo.ContentType);
    }

    private static BrandResponse WithETag(Brand brand, HttpResponse response)
    {
        var body = BrandResponse.From(brand);
        response.Headers.ETag = ETags.Of(body);
        return body;
    }

    private static Action<Brand> Precondition(string? ifMatch) => current => ETags.Require(ifMatch, ETags.Of(BrandResponse.From(current)), ETagSource);
}
