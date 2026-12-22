using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Application.Billing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Core.Billing;

namespace SCalenderPlus.Api.Administration;

/// <summary>Paid plans given by an admin (docs/product/plans.md "Plans given by an admin"); part of the admin console.</summary>
internal static class PlanGrantEndpoints
{
    public static void MapPlanGrants(this RouteGroupBuilder admin)
    {
        admin.MapGet("/plan-grants", ListAsync).WithName("AdminListPlanGrants")
            .WithSummary("The plans given to a user or an organization, newest first")
            .WithDescription("enabled: false on an instance without billing. subscribed: a paid subscription is active, so nothing can be given.");
        admin.MapPost("/plan-grants", CreateAsync).WithName("AdminCreatePlanGrant")
            .WithSummary("Give a user Pro or an organization Team without a subscription")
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
        return TypedResults.Ok(new AdminPlanGrantListResponse(overview.Enabled, overview.Subscribed, [.. overview.Grants.Select(g => AdminPlanGrantResponse.From(g, now))]));
    }

    private static async Task<Ok<AdminPlanGrantResponse>> CreateAsync(
        CreatePlanGrantRequest request, ClaimsPrincipal principal, PlanGrantService grants, IClock clock, CancellationToken cancellationToken)
    {
        var endsAt = request.EndsAt is { } end ? Instant.FromDateTimeOffset(end) : (Instant?)null;
        var grant = await grants.GrantAsync(principal.UserId(), ParseType(request.SubjectType), request.SubjectId!.Value, endsAt, request.Note, cancellationToken).ConfigureAwait(false);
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

/// <param name="Active">It gives the plan now.</param>
/// <param name="EndsAt">When it ends by itself; null: until revoked.</param>
/// <param name="Note">For the admins; the customer never sees it.</param>
/// <param name="RevokedAt">When it was taken back or replaced.</param>
public sealed record AdminPlanGrantResponse(Guid Id, string Plan, bool Active, DateTimeOffset? EndsAt, string? Note, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt)
{
    internal static AdminPlanGrantResponse From(PlanGrant g, Instant now) => new(
        g.Id, g.Plan.ToString().ToLowerInvariant(), g.IsActive(now), g.EndsAt?.ToDateTimeOffset(), g.Note, g.CreatedAt.ToDateTimeOffset(), g.RevokedAt?.ToDateTimeOffset());
}

public sealed record AdminPlanGrantListResponse(bool Enabled, bool Subscribed, IReadOnlyList<AdminPlanGrantResponse> Items);

public sealed class CreatePlanGrantRequest
{
    /// <summary><c>user</c> (gets Pro) or <c>organization</c> (gets Team).</summary>
    [Required]
    public string SubjectType { get; init; } = string.Empty;

    [Required]
    public Guid? SubjectId { get; init; }

    /// <summary>When it ends by itself; null: until revoked.</summary>
    public DateTimeOffset? EndsAt { get; init; }

    /// <summary>For the admins, such as an invoice number.</summary>
    [StringLength(PlanGrant.MaxNoteLength)]
    public string? Note { get; init; }
}
