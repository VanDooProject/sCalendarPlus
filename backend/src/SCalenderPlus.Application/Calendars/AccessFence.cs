using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Calendars;

/// <summary>
/// Serializes writes that depend on access with changes of access (issue #64, permissions.md §8): a write either
/// commits before a revocation (which then sees what it wrote) or is decided by the state after it. Both sides lock
/// the rows that carry the access before they read it:
/// <list type="bullet">
/// <item>Event writes (<see cref="ForWriteAsync"/>): the calendar and the actor <b>shared</b>, so writes don't block each other.</item>
/// <item>Access changes (<see cref="ForChangeAsync"/>; grants, role defaults, overrides, memberships, deletions): the
/// calendars, groups and users they affect <b>exclusively</b>.</item>
/// </list>
/// The calendar row covers grants, role defaults and overrides; the user row covers group memberships (which decide
/// levels on calendars and events). Call it inside <see cref="IAppDbContext.InTransactionAsync"/> before the level
/// check. Lock order, to avoid deadlocks: event advisory lock, calendars, groups, users (each by id), plan-subject
/// and UID advisory locks.
/// </summary>
public sealed class AccessFence(IAppDbContext db, CalendarAccessLoader access)
{
    /// <summary>Before <paramref name="actorId"/>'s level is read for a write into <paramref name="calendarId"/>.</summary>
    public async Task ForWriteAsync(Guid actorId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        await db.LockRowsAsync(LockedTable.Calendars, [calendarId], exclusive: false, cancellationToken).ConfigureAwait(false);
        await db.LockRowsAsync(LockedTable.Users, [actorId], exclusive: false, cancellationToken).ConfigureAwait(false);
        access.ForgetPrincipals();
    }

    /// <summary>
    /// Before access is changed: <paramref name="users"/> are the actor (whose rights decide) and everyone whose
    /// memberships change or whom the change names. A second call in the same transaction may only add rows that come
    /// later in the lock order.
    /// </summary>
    public async Task ForChangeAsync(
        IReadOnlyCollection<Guid> calendars,
        IReadOnlyCollection<Guid> groups,
        IReadOnlyCollection<Guid> users,
        CancellationToken cancellationToken = default)
    {
        await db.LockRowsAsync(LockedTable.Calendars, calendars, exclusive: true, cancellationToken).ConfigureAwait(false);
        await db.LockRowsAsync(LockedTable.Groups, groups, exclusive: true, cancellationToken).ConfigureAwait(false);
        await db.LockRowsAsync(LockedTable.Users, users, exclusive: true, cancellationToken).ConfigureAwait(false);
        access.ForgetPrincipals();
    }

    /// <summary>The groups and users among <paramref name="principals"/> (<c>anonymous</c> and <c>everyone</c> have no row to lock).</summary>
    internal static (IReadOnlyList<Guid> Groups, IReadOnlyList<Guid> Users) IdsOf(IEnumerable<Principal> principals)
    {
        var byType = principals.ToLookup(p => p.Type, p => p.Id);
        return ([.. byType[PrincipalType.Group].Select(id => id!.Value)], [.. byType[PrincipalType.User].Select(id => id!.Value)]);
    }

    /// <summary>The calendars whose levels depend on memberships of <paramref name="groupId"/>: owned by it or granted to it.</summary>
    public async Task<IReadOnlyList<Guid>> CalendarsOfGroupAsync(Guid groupId, CancellationToken cancellationToken = default) =>
        await db.Calendars.AsNoTracking()
            .Where(c => c.OwnerGroupId == groupId
                || db.CalendarGrants.Any(g => g.CalendarId == c.Id && g.PrincipalType == PrincipalType.Group && g.PrincipalId == groupId))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}
