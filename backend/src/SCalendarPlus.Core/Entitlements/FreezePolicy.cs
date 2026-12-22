using NodaTime;

namespace SCalendarPlus.Core.Entitlements;

/// <summary>A calendar or group that counts against a limit.</summary>
/// <param name="Limit">The limit of its own plan subject (null = unlimited); usually the same for all of an owner.</param>
public sealed record FreezeCandidate(Guid Id, Instant CreatedAt, bool IsFrozen, int? Limit);

/// <summary>
/// Which resources of an owner stay active when there are more than the plan allows (docs/product/plans.md
/// "Downgrade"): nothing is deleted, the rest is frozen (read-only).
/// </summary>
public static class FreezePolicy
{
    /// <summary>
    /// The ids that are active: first the ones the owner chose, then those that are active already, then the frozen
    /// ones, each oldest first. So the newest are frozen, room that appears goes to the oldest frozen one, and a
    /// choice made earlier survives every later run.
    /// </summary>
    public static IReadOnlySet<Guid> Active(IEnumerable<FreezeCandidate> candidates, IReadOnlyCollection<Guid>? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var preferred = chosen?.ToHashSet() ?? [];
        var active = new HashSet<Guid>();
        foreach (var candidate in candidates
            .OrderByDescending(c => preferred.Contains(c.Id))
            .ThenBy(c => c.IsFrozen)
            .ThenBy(c => c.CreatedAt)
            .ThenBy(c => c.Id))
        {
            if (candidate.Limit is not { } limit || active.Count < limit)
            {
                active.Add(candidate.Id);
            }
        }

        return active;
    }
}
