using Microsoft.EntityFrameworkCore;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Persistence;

/// <summary>
/// The unit of work of a use case (implemented by the EF Core <c>AppDbContext</c>): changes staged by
/// services such as <c>IJobScheduler.Enqueue</c> or <c>IAuditLog.Record</c> are committed together, in one
/// transaction, by <see cref="SaveChangesAsync"/>. Entity sets are added here as the domain grows.
/// </summary>
public interface IAppDbContext
{
    DbSet<Group> Groups { get; }

    DbSet<GroupMember> GroupMembers { get; }

    DbSet<GroupInvite> GroupInvites { get; }

    DbSet<Calendar> Calendars { get; }

    DbSet<CalendarGrantEntry> CalendarGrants { get; }

    /// <summary>Personal overlays of calendars (<c>user_calendar_prefs</c>): hidden, color.</summary>
    DbSet<CalendarPrefs> CalendarPrefs { get; }

    /// <summary>
    /// Events: read only through <c>Events.EventQueryService</c> (permission-aware) and added only through
    /// <c>Events.EventWriter</c> — an architecture test forbids every other use (tenant isolation, permissions.md §8).
    /// </summary>
    DbSet<Event> Events { get; }

    /// <summary>
    /// Modified and cancelled occurrences of series (<c>event_exceptions</c>): event data like <see cref="Events"/>,
    /// so the same rule applies — only <c>Events.EventQueryService</c> and <c>Events.EventWriter</c> use it.
    /// </summary>
    DbSet<EventExceptionEntry> EventExceptions { get; }

    /// <summary>The sync log (<c>calendar_changes</c>), appended by <c>Events.EventWriter</c>.</summary>
    DbSet<CalendarChange> CalendarChanges { get; }

    /// <summary>Earlier versions of events (<c>event_revisions</c>), appended by <c>Events.EventWriter</c>; read only after a level check on the event.</summary>
    DbSet<EventRevision> EventRevisions { get; }

    /// <summary>Event permission overrides (<c>event_overrides</c>), changed only by the override use cases and the membership lifecycle.</summary>
    DbSet<EventOverrideEntry> EventOverrides { get; }

    /// <summary>Linked Telegram chats and per-type settings (<c>telegram_links</c>).</summary>
    DbSet<TelegramLink> TelegramLinks { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="operation"/> in one database transaction, for use cases whose collaborators save on
    /// their own (e.g. ASP.NET Core Identity's user manager): every <see cref="SaveChangesAsync"/> inside commits
    /// only when the operation completes; an exception rolls all of them back.
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a transaction-scoped exclusive lock on <paramref name="key"/> (PostgreSQL advisory lock, released at
    /// commit or rollback): serializes check-then-insert sequences such as plan-limit counts. Call it inside
    /// <see cref="InTransactionAsync"/>.
    /// </summary>
    Task LockAsync(Guid key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks the existing rows <paramref name="ids"/> of <paramref name="table"/> until the commit or rollback, in id
    /// order: exclusively (<c>FOR NO KEY UPDATE</c>, the lock of an <c>UPDATE</c>) or shared (<c>FOR SHARE</c>). Call it
    /// inside <see cref="InTransactionAsync"/>, before reading what the lock protects; use cases go through
    /// <c>Calendars.AccessFence</c>, which keeps the lock order.
    /// </summary>
    Task LockRowsAsync(LockedTable table, IReadOnlyCollection<Guid> ids, bool exclusive, CancellationToken cancellationToken = default);

    /// <summary>
    /// The end of the readable sync log: every <see cref="CalendarChange"/> with a smaller <see cref="CalendarChange.Xid"/>
    /// is committed (or rolled back). <c>DatabaseId</c> tells databases of one server apart (a restored backup has
    /// another one), since transaction numbers mean nothing across them.
    /// </summary>
    Task<ChangeHorizon> ChangeHorizonAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IAppDbContext.ChangeHorizonAsync"/>
public sealed record ChangeHorizon(uint DatabaseId, ulong Xid);

/// <summary>The tables whose rows fence access (<see cref="IAppDbContext.LockRowsAsync"/>).</summary>
public enum LockedTable
{
    Calendars,
    Groups,
    Users,

    /// <summary>Exclusive only, after the access locks: numbers the revisions of an event one after another.</summary>
    Events,
}
