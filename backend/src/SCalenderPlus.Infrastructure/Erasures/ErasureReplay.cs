using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Erasures;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Erasures;

/// <summary>What a replay deleted again.</summary>
public sealed record ErasureReplayResult(int Accounts, int Groups, int Calendars, int Events)
{
    public int Total => Accounts + Groups + Calendars + Events;
}

/// <summary>
/// Repeats recorded deletions whose subject exists again because a backup was restored. Runs the code of the original
/// deletion, each subject in its own transaction, so an interrupted run continues with the next one.
/// </summary>
public sealed class ErasureReplay(IServiceScopeFactory scopes)
{
    /// <summary>Whether a deleted subject exists again. Needs only the database, no application services.</summary>
    public static async Task<bool> IsNeededAsync(AppDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await Subjects(db, ErasureKinds.Calendar).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Group).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Account).AnyAsync(cancellationToken).ConfigureAwait(false)
            || await Subjects(db, ErasureKinds.Event).AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Calendars before their groups (a group with calendars cannot be deleted), events last (most went with their calendar).</summary>
    public async Task<ErasureReplayResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var calendars = await RepeatAsync(ErasureKinds.Calendar, (s, id, ct) => s.GetRequiredService<CalendarService>().EraseAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var groups = await RepeatAsync(ErasureKinds.Group, (s, id, ct) => s.GetRequiredService<GroupService>().EraseAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var accounts = await RepeatAsync(ErasureKinds.Account, (s, id, ct) => s.GetRequiredService<AccountPurgeService>().RepeatAsync(id, ct), cancellationToken).ConfigureAwait(false);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var events = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync(
                $"DELETE FROM events USING erasures WHERE erasures.kind = {ErasureKinds.Event} AND erasures.subject_id = events.id",
                cancellationToken).ConfigureAwait(false);
            return new ErasureReplayResult(accounts, groups, calendars, events);
        }
    }

    private static IQueryable<Guid> Subjects(AppDbContext db, string kind)
    {
        var erased = db.Set<Erasure>().Where(e => e.Kind == kind).Select(e => e.SubjectId);
        return kind switch
        {
            ErasureKinds.Account => db.Users.Where(u => erased.Contains(u.Id)).Select(u => u.Id),
            ErasureKinds.Group => db.Groups.Where(g => erased.Contains(g.Id)).Select(g => g.Id),
            ErasureKinds.Calendar => db.Calendars.Where(c => erased.Contains(c.Id)).Select(c => c.Id),
            _ => db.Database.SqlQuery<Guid>($"SELECT e.id AS \"Value\" FROM events e JOIN erasures x ON x.subject_id = e.id AND x.kind = {ErasureKinds.Event}"),
        };
    }

    private async Task<int> RepeatAsync(string kind, Func<IServiceProvider, Guid, CancellationToken, Task<bool>> erase, CancellationToken cancellationToken)
    {
        List<Guid> ids;
        var lookup = scopes.CreateAsyncScope();
        await using (lookup.ConfigureAwait(false))
        {
            ids = await Subjects(lookup.ServiceProvider.GetRequiredService<AppDbContext>(), kind).ToListAsync(cancellationToken).ConfigureAwait(false);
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
