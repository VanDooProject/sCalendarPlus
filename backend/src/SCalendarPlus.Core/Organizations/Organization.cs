using NodaTime;

namespace SCalendarPlus.Core.Organizations;

/// <summary>
/// An organization (<c>organizations</c>, docs/product/plans.md "Team"): pays for the groups that belong to it. It
/// gives nobody access to their calendars; that stays with the roles in each group.
/// </summary>
public sealed class Organization
{
    public const int NameMaxLength = 100;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Who created it (kept as a tombstone, no reference).</summary>
    public Guid CreatedBy { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>A membership (<c>organization_members</c>, PK <c>(organization_id, user_id)</c>).</summary>
public sealed class OrganizationMember
{
    public Guid OrganizationId { get; set; }

    public Guid UserId { get; set; }

    public OrganizationRole Role { get; set; }

    public Instant JoinedAt { get; set; }
}
