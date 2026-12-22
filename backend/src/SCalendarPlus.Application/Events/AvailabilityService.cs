using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Events;

/// <summary>A person or group whose busy times are asked for.</summary>
public readonly record struct AvailabilityPrincipal(PrincipalType Type, Guid Id);

/// <summary>When someone is busy: merged, ordered intervals within the window.</summary>
/// <param name="Known">
/// The actor sees at least one of their calendars. False means "unknown", not "free" — also for ids that don't exist.
/// </param>
public sealed record PrincipalAvailability(AvailabilityPrincipal Principal, bool Known, IReadOnlyList<Interval> Busy);

/// <param name="Truncated">The window has too many events: busy times may be missing; ask for a smaller one.</param>
public sealed record Availability(IReadOnlyList<PrincipalAvailability> Items, bool Truncated);

/// <summary>
/// Busy times of people and groups (roadmap M8) as far as the actor may see them (permissions.md §8 "derived
/// surfaces"): the opaque events in the calendars a person or group owns, read through
/// <see cref="EventQueryService.WindowAsync"/>, so each event counts only from the actor's level <c>free_busy</c> on.
/// Only intervals leave here, no event data. Group calendars count for the group, not for its members.
/// </summary>
public sealed class AvailabilityService(IAppDbContext db, CalendarAccessLoader calendars, EventQueryService queries)
{
    public const int MaxPrincipals = 200;

    /// <summary>Longest window: six weeks (a month view).</summary>
    public static readonly Duration MaxWindow = Duration.FromDays(43);

    /// <param name="zone">Places all-day events.</param>
    public async Task<Availability> GetAsync(Guid actorId, IReadOnlyCollection<AvailabilityPrincipal> principals, Instant from, Instant to, DateTimeZone zone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principals);
        ArgumentNullException.ThrowIfNull(zone);
        if (principals.Count is 0 or > MaxPrincipals)
        {
            throw Validation.Failed("principals", $"Give 1 to {MaxPrincipals} people or groups.");
        }

        if (to - from > MaxWindow)
        {
            throw Validation.Failed("to", $"The window may span at most {MaxWindow.Days} days.");
        }

        var users = principals.Where(p => p.Type == PrincipalType.User).Select(p => p.Id).ToList();
        var groups = principals.Where(p => p.Type == PrincipalType.Group).Select(p => p.Id).ToList();
        var owners = await db.Calendars.AsNoTracking()
            .Where(c => (c.OwnerUserId != null && users.Contains(c.OwnerUserId.Value)) || (c.OwnerGroupId != null && groups.Contains(c.OwnerGroupId.Value)))
            .Select(c => new { c.Id, c.OwnerUserId, c.OwnerGroupId })
            .ToDictionaryAsync(
                c => c.Id,
                c => c.OwnerUserId is { } user ? new AvailabilityPrincipal(PrincipalType.User, user) : new AvailabilityPrincipal(PrincipalType.Group, c.OwnerGroupId!.Value),
                cancellationToken).ConfigureAwait(false);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var known = (await calendars.VisibleAsync(principal, owners.Keys, cancellationToken).ConfigureAwait(false))
            .Select(v => owners[v.Calendar.Id]).ToHashSet();
        var window = await queries.WindowAsync(actorId, new EventWindowQuery(from, to, owners.Keys, zone, ExpandOccurrences: true), cancellationToken).ConfigureAwait(false);
        var busy = window.Items.Where(IsBusy).ToLookup(v => owners[v.Event.CalendarId], v => Clip(v, from, to, zone));
        return new Availability(
            [.. principals.Distinct().Select(p => new PrincipalAvailability(p, known.Contains(p), Merge(busy[p])))],
            window.Truncated);
    }

    /// <summary>A cancelled event frees the time, but who sees only busy times isn't told that it is cancelled.</summary>
    private static bool IsBusy(EventView view) =>
        (view.Occurrence?.Transparency ?? view.Event.Transparency) == EventTransparency.Opaque
        && (EventVisibility.IsBusyOnly(view.Level) || (view.Occurrence?.Status ?? view.Event.Status) != EventStatus.Cancelled);

    private static Interval Clip(EventView view, Instant from, Instant to, DateTimeZone zone)
    {
        var times = view.Occurrence?.Times ?? view.Event.Times;
        var (start, end) = times.AllDay
            ? (zone.AtStartOfDay(times.StartDate!.Value).ToInstant(), zone.AtStartOfDay(times.EndDate!.Value).ToInstant())
            : (times.StartUtc, times.EndUtc);
        start = Instant.Max(start, from);
        return new Interval(start, Instant.Max(start, Instant.Min(end, to)));
    }

    /// <summary>Joins overlapping and adjacent intervals; empty ones (zero-length events) take no time.</summary>
    private static List<Interval> Merge(IEnumerable<Interval> intervals)
    {
        var merged = new List<Interval>();
        foreach (var next in intervals.Where(i => i.Start < i.End).OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && next.Start <= merged[^1].End)
            {
                merged[^1] = new Interval(merged[^1].Start, Instant.Max(merged[^1].End, next.End));
            }
            else
            {
                merged.Add(next);
            }
        }

        return merged;
    }
}
