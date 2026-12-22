using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Calendars;

namespace SCalenderPlus.Application.Entitlements;

/// <summary>What a billing owner uses of the plan limits, counted live with the same queries that enforce them.</summary>
public sealed record PlanUsage(
    int OwnedCalendars,
    int OwnedGroups,
    int EventsWithOverrides,
    IReadOnlyList<CreatorUsage> EventsWithOverridesByCreator,
    IReadOnlyList<GroupUsage> MembersPerGroup);

/// <param name="UserId">Null for events without a creator.</param>
/// <param name="DisplayName">Null when the account no longer exists.</param>
public sealed record CreatorUsage(Guid? UserId, string? DisplayName, int Count);

public sealed record GroupUsage(Guid GroupId, string Name, int Members);

internal static class PlanSubjectQueries
{
    /// <summary>Calendars whose plan subject is <paramref name="billingOwnerId"/>: their own and those of groups they bill.</summary>
    public static IQueryable<Calendar> CalendarsBilledTo(this IAppDbContext db, Guid billingOwnerId) =>
        db.Calendars.Where(c => c.OwnerUserId == billingOwnerId || db.Groups.Any(g => g.Id == c.OwnerGroupId && g.OwnerUserId == billingOwnerId));
}

/// <summary>Usage meters (plans.md principle 4) of the signed-in user as a billing owner.</summary>
public sealed class PlanUsageService(IAppDbContext db, EventQueryService events, IUserDirectory users, IClock clock)
{
    public async Task<PlanUsage> GetAsync(Guid billingOwnerId, CancellationToken cancellationToken = default)
    {
        var calendars = await db.CalendarsBilledTo(billingOwnerId).CountAsync(cancellationToken).ConfigureAwait(false);
        var groups = await db.Groups.AsNoTracking()
            .Where(g => g.OwnerUserId == billingOwnerId)
            .Select(g => new { g.Id, g.Name, Members = db.GroupMembers.Count(m => m.GroupId == g.Id) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byCreator = await events.ActiveEventsWithOverridesByCreatorAsync(billingOwnerId, clock.GetCurrentInstant(), cancellationToken).ConfigureAwait(false);
        var names = await users.GetAsync([.. byCreator.Select(c => c.CreatorId).OfType<Guid>()], cancellationToken).ConfigureAwait(false);
        return new(
            calendars,
            groups.Count,
            byCreator.Sum(c => c.Count),
            [.. byCreator.Select(c => new CreatorUsage(c.CreatorId, c.CreatorId is { } id && names.TryGetValue(id, out var user) ? user.DisplayName : null, c.Count))],
            [.. groups.OrderByDescending(g => g.Members).ThenBy(g => g.Id).Select(g => new GroupUsage(g.Id, g.Name, g.Members))]);
    }
}
