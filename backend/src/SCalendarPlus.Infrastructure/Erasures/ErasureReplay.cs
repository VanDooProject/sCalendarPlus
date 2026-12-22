using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Erasures;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Organizations;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Erasures;

/// <summary>What a replay deleted again.</summary>
/// <param name="KeptBack">Accounts and groups it left alone (<c>kind id</c>), see <see cref="ErasureReplay"/>.</param>
public sealed record ErasureReplayResult(int Accounts, int Organizations, int Groups, int Calendars, int Events, int Bookings, IReadOnlyList<string> KeptBack)
{
    public int Total => Accounts + Organizations + Groups + Calendars + Events + Bookings;
}

/// <summary>
/// Repeats recorded deletions whose subject exists again because a backup was restored. Runs the code of the original
/// deletion, each subject in its own transaction, so an interrupted run continues with the next one.
/// <para>
/// Everything that was deleted together with an account or group has a record of its own. What such a subject still
/// owns after those were repeated was not deleted: it belonged to someone else by then (calendar transferred, others
/// joined the group), which the backup doesn't know. Deleting it would destroy that person's data, so the subject is
/// kept back and reported for the operator to decide.
/// </para>
/// </summary>
public sealed class ErasureReplay(IServiceScopeFactory scopes)
{
    /// <summary>Whether a deleted subject exists again. Needs only the database, no application services.</summary>
    public static async Task<bool> IsNeededAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await Subjects(db, ErasureKinds.Calendar).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Group).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Organization).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Account).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Booking).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Event).AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Calendars before their groups (a group with calendars cannot be deleted), events and bookings last (most went with their calendar).</summary>
    public async Task<ErasureReplayResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var calendars = await RepeatAsync(ErasureKinds.Calendar, (s, id, ct) => s.GetRequiredService<CalendarService>().EraseAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var keptBack = new List<string>();
        var groups = await RepeatAsync(ErasureKinds.Group, (s, id, ct) => s.GetRequiredService<GroupService>().EraseAsync(id, ct), cancellationToken, keptBack).ConfigureAwait(false);
        // Its groups are kept and billed to their billing owners, as they were when it was deleted.
        var organizations = await RepeatAsync(ErasureKinds.Organization, (s, id, ct) => s.GetRequiredService<OrganizationAccountPurge>().EraseAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var accounts = await RepeatAsync(ErasureKinds.Account, (s, id, ct) => s.GetRequiredService<AccountPurgeService>().RepeatAsync(id, ct), cancellationToken, keptBack).ConfigureAwait(false);
        var bookings = await RepeatAsync(ErasureKinds.Booking, (s, id, ct) => s.GetRequiredService<BookingGuestData>().EraseAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var events = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync(
                $"DELETE FROM events USING erasures WHERE erasures.kind = {ErasureKinds.Event} AND erasures.subject_id = events.id",
                cancellationToken).ConfigureAwait(false);
            return new ErasureReplayResult(accounts, organizations, groups, calendars, events, bookings, keptBack);
        }
    }

    private static IQueryable<Guid> Subjects(AppDbContext db, string kind)
    {
        var erased = db.Set<Erasure>().Where(e => e.Kind == kind).Select(e => e.SubjectId);
        return kind switch
        {
            ErasureKinds.Account => db.Users.Where(u => erased.Contains(u.Id)).Select(u => u.Id),
            ErasureKinds.Group => db.Groups.Where(g => erased.Contains(g.Id)).Select(g => g.Id),
            ErasureKinds.Organization => db.Organizations.Where(o => erased.Contains(o.Id)).Select(o => o.Id),
            ErasureKinds.Booking => db.Bookings.Where(b => erased.Contains(b.Id)).Select(b => b.Id),
            ErasureKinds.Calendar => db.Calendars.Where(c => erased.Contains(c.Id)).Select(c => c.Id),
            _ => db.Database.SqlQuery<Guid>($"SELECT e.id AS \"Value\" FROM events e JOIN erasures x ON x.subject_id = e.id AND x.kind = {ErasureKinds.Event}"),
        };
    }

    /// <summary>Recorded accounts and groups that still own something nobody deleted.</summary>
    private static IQueryable<Guid> StillOwning(AppDbContext db, string kind) => kind == ErasureKinds.Group
        ? Subjects(db, kind).Where(id => db.Calendars.Any(c => c.OwnerGroupId == id))
        : Subjects(db, kind).Where(id => db.Calendars.Any(c => c.OwnerUserId == id)
            || db.GroupMembers.Any(m => m.UserId == id && !db.GroupMembers.Any(o => o.GroupId == m.GroupId && o.UserId != id))
            || db.OrganizationMembers.Any(m => m.UserId == id && !db.OrganizationMembers.Any(o => o.OrganizationId == m.OrganizationId && o.UserId != id)));

    private async Task<int> RepeatAsync(
        string kind,
        Func<IServiceProvider, Guid, CancellationToken, Task<bool>> erase,
        CancellationToken cancellationToken,
        List<string>? keptBack = null)
    {
        List<Guid> ids;
        var lookup = scopes.CreateAsyncScope();
        await using (lookup.ConfigureAwait(false))
        {
            var db = lookup.ServiceProvider.GetRequiredService<AppDbContext>();
            ids = await Subjects(db, kind).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (keptBack is not null)
            {
                var owning = await StillOwning(db, kind).ToListAsync(cancellationToken).ConfigureAwait(false);
                ids.RemoveAll(owning.Contains);
                keptBack.AddRange(owning.Select(id => $"{kind} {id}"));
            }
        }

        var count = 0;
        foreach (var id in ids)
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                count += await erase(scope.ServiceProvider, id, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
        }

        return count;
    }
}
