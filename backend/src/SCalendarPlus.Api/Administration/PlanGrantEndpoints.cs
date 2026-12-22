using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Application.Billing;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.Branding;

namespace SCalendarPlus.Api.Administration;

/// <summary>Paid plans given by an admin (docs/product/plans.md "Plans given by an admin"); part of the admin console.</summary>
internal static class PlanGrantEndpoints
{
    internal const string Branding = "branding";

    public static void MapPlanGrants(this RouteGroupBuilder admin)
    {
        admin.MapGet("/plan-grants", ListAsync).WithName("AdminListPlanGrants")
            .WithSummary("The plans given to a user or an organization, newest first")
            .WithDescription("enabled: false on an instance without billing. subscribed, brandingSubscribed: a paid subscription of the plan or of own branding is active, so it can't be given.");
        admin.MapPost("/plan-grants", CreateAsync).WithName("AdminCreatePlanGrant")
            .WithSummary("Give a user Pro, an organization Team, or either own branding, without a subscription")
            .WithDescription("Applies at once and replaces the current grant. 409 subscription_exists while a paid subscription is active, 409 conflict without billing.");
        admin.MapDelete("/plan-grants/{id:guid}", RevokeAsync).WithName("AdminRevokePlanGrant")
            .WithSummary("Take a given plan back now (idempotent)")
            .WithDescription("The usual downgrade follows; nothing is deleted.");
    }

    private static async Task<Ok<AdminPlanGrantListResponse>> ListAsync(
        [FromQuery] string subjectType, [FromQuery] Guid subjectId, PlanGrantService grants, IClock clock, CancellationToken cancellationToken)
    {
        var overview = await grants.GetAsync(ParseType(subjectType), subjectId, cancellationToken).ConfigureAwait(false);
        var now = clock.GetCurrentInstant();
        return TypedResults.Ok(new AdminPlanGrantListResponse(overview.Enabled, overview.Subscribed, overview.BrandingSubscribed, [.. overview.Grants.Select(g => AdminPlanGrantResponse.From(g, now))]));
    }

    private static async Task<Ok<AdminPlanGrantResponse>> CreateAsync(
        CreatePlanGrantRequest request, ClaimsPrincipal principal, PlanGrantService grants, IClock clock, CancellationToken cancellationToken)
    {
        var endsAt = request.EndsAt is { } end ? Instant.FromDateTimeOffset(end) : (Instant?)null;
        var addOn = request.AddOn switch
        {
            null => (AddOn?)null,
            Branding => AddOn.Branding,
            _ => throw Validation.Failed("addOn", "Use branding."),
        };
        var grant = await grants.GrantAsync(
            principal.UserId(),
            ParseType(request.SubjectType),
            request.SubjectId!.Value,
            endsAt,
            request.Note,
            addOn,
            new BrandingLimits(request.MaxBrands, request.MaxPagesPerBrand),
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(AdminPlanGrantResponse.From(grant, clock.GetCurrentInstant()));
    }

    private static async Task<NoContent> RevokeAsync(Guid id, PlanGrantService grants, CancellationToken cancellationToken)
    {
        await grants.RevokeAsync(id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static BillingSubjectType ParseType(string value) => value switch
    {
        "user" => BillingSubjectType.User,
        "organization" => BillingSubjectType.Organization,
        _ => throw Validation.Failed("subjectType", "Use user or organization."),
    };
}

/// <param name="Plan"><c>free</c> when it gives an add-on.</param>
/// <param name="AddOn"><c>branding</c> when it gives own branding instead of a plan.</param>
/// <param name="MaxBrands">Custom number of brands; null: as the plan's.</param>
/// <param name="MaxPagesPerBrand">Custom number of booking pages per brand; null: as the plan's.</param>
/// <param name="Active">It gives the plan or add-on now.</param>
/// <param name="EndsAt">When it ends by itself; null: until revoked.</param>
/// <param name="Note">For the admins; the customer never sees it.</param>
/// <param name="RevokedAt">When it was taken back or replaced.</param>
public sealed record AdminPlanGrantResponse(
    Guid Id,
    string Plan,
    string? AddOn,
    int? MaxBrands,
    int? MaxPagesPerBrand,
    bool Active,
    DateTimeOffset? EndsAt,
    string? Note,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt)
{
    internal static AdminPlanGrantResponse From(PlanGrant g, Instant now) => new(
        g.Id,
        g.Plan.ToString().ToLowerInvariant(),
        g.AddOn is null ? null : PlanGrantEndpoints.Branding,
        g.MaxBrands,
        g.MaxPagesPerBrand,
        g.IsActive(now),
        g.EndsAt?.ToDateTimeOffset(),
        g.Note,
        g.CreatedAt.ToDateTimeOffset(),
        g.RevokedAt?.ToDateTimeOffset());
}

public sealed record AdminPlanGrantListResponse(bool Enabled, bool Subscribed, bool BrandingSubscribed, IReadOnlyList<AdminPlanGrantResponse> Items);

public sealed class CreatePlanGrantRequest
{
    /// <summary><c>user</c> (gets Pro) or <c>organization</c> (gets Team).</summary>
    [Required]
    public string SubjectType { get; init; } = string.Empty;

    [Required]
    public Guid? SubjectId { get; init; }

    /// <summary><c>branding</c>: give own branding instead of the plan. It works while the customer has a paid or given plan.</summary>
    public string? AddOn { get; init; }

    /// <summary>With own branding: a custom number of brands; null: as the plan's.</summary>
    [Range(1, 200)]
    public int? MaxBrands { get; init; }

    /// <summary>With own branding: a custom number of booking pages per brand; null: as the plan's.</summary>
    [Range(1, 1000)]
    public int? MaxPagesPerBrand { get; init; }

    /// <summary>When it ends by itself; null: until revoked.</summary>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>For the admins, such as an invoice number.</summary>
    [StringLength(PlanGrant.MaxNoteLength)]
    public string? Note { get; init; }
}
