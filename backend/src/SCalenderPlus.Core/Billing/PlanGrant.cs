using NodaTime;
using SCalenderPlus.Core.Entitlements;

namespace SCalenderPlus.Core.Billing;

/// <summary>
/// A paid plan or add-on given by an instance admin without a subscription (<c>plan_grants</c>), such as one paid by invoice.
/// Never changed after it was given, except for its end: a new grant replaces the one before.
/// </summary>
public sealed class PlanGrant
{
    public const int MaxNoteLength = 500;

    public Guid Id { get; set; }

    public BillingSubjectType SubjectType { get; set; }

    public Guid SubjectId { get; set; }

    /// <summary>The plan it gives; <see cref="Entitlements.Plan.Free"/> for an add-on, which gives none.</summary>
    public Plan Plan { get; set; }

    /// <summary>Set when it gives an add-on instead of a plan.</summary>
    public AddOn? AddOn { get; set; }

    /// <summary>A custom size of <see cref="Billing.AddOn.Branding"/> (resellers); null: what the plan's size includes.</summary>
    public int? MaxBrands { get; set; }

    /// <inheritdoc cref="MaxBrands"/>
    public int? MaxPagesPerBrand { get; set; }

    /// <summary>When it ends by itself; null: until revoked.</summary>
    public Instant? EndsAt { get; set; }

    /// <summary>Why, for the admins; never shown to the subject.</summary>
    public string? Note { get; set; }

    public Guid CreatedBy { get; set; }

    public Instant CreatedAt { get; set; }

    /// <summary>When an admin took it back or replaced it; only before it ended by itself.</summary>
    public Instant? RevokedAt { get; set; }

    /// <summary>When it stopped or will stop granting the plan; null while no end is known.</summary>
    public Instant? EntitledUntil => RevokedAt ?? EndsAt;

    public bool IsActive(Instant now) => EntitledUntil is not { } until || now < until;
}
