using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Core.Entitlements;

/// <summary>How many distinct people reach what one plan subject pays for.</summary>
/// <param name="Editors">Can create or change content somewhere (docs/product/plans.md "Seat definition").</param>
/// <param name="Readers">Everyone else who sees anything, busy times included.</param>
public readonly record struct Audience(int Editors, int Readers)
{
    /// <summary>Team starts at three seats.</summary>
    public const int MinSeats = 3;

    /// <summary>Read-only people per seat that are free; beyond them, each further ten (or part of it) count as one seat.</summary>
    public const int ReadersPerSeat = 10;

    /// <summary>The seats Team charges for this audience.</summary>
    public int Seats
    {
        get
        {
            var seats = Math.Max(MinSeats, Editors);
            var beyond = Math.Max(0, Readers - (seats * ReadersPerSeat));
            return seats + ((beyond + ReadersPerSeat - 1) / ReadersPerSeat);
        }
    }
}

/// <summary>
/// The access rules of all calendars of one plan subject, as plain data. Changes are tried out on a copy
/// (<c>With…</c>), so a limit can be checked before anything is written.
/// </summary>
/// <param name="Calendars">Every calendar of the subject.</param>
/// <param name="Events">Their active (not ended) events with overrides; others follow the calendar.</param>
/// <param name="Members">Members with their roles, by group: every one of <see cref="GroupIds"/>.</param>
public sealed record AudienceRules(
    IReadOnlyList<CalendarAcl> Calendars,
    IReadOnlyList<EventAcl> Events,
    IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, GroupRole>> Members)
{
    /// <summary>The groups that own a calendar or are named by a rule.</summary>
    public IEnumerable<Guid> GroupIds =>
        Calendars.SelectMany(c => c.Grants.Select(g => g.Principal).Prepend(c.Owner))
            .Concat(Events.SelectMany(e => e.Overrides).Select(o => o.Principal))
            .Where(p => p.Type == PrincipalType.Group).Select(p => p.Id!.Value).Distinct();

    /// <summary>With <paramref name="userId"/> as a member of <paramref name="groupId"/> in <paramref name="role"/>.</summary>
    public AudienceRules WithMember(Guid groupId, Guid userId, GroupRole role)
    {
        var group = new Dictionary<Guid, GroupRole>(Members.GetValueOrDefault(groupId) ?? new Dictionary<Guid, GroupRole>()) { [userId] = role };
        return this with { Members = new Dictionary<Guid, IReadOnlyDictionary<Guid, GroupRole>>(Members) { [groupId] = group } };
    }

    /// <summary>With <paramref name="calendar"/> added, or in place of the one with its id.</summary>
    public AudienceRules WithCalendar(CalendarAcl calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return this with { Calendars = [.. Calendars.Where(c => c.CalendarId != calendar.CalendarId), calendar] };
    }

    /// <summary>With <paramref name="ev"/> added, or in place of the one with its id.</summary>
    public AudienceRules WithEvent(EventAcl ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        return this with { Events = [.. Events.Where(e => e.EventId != ev.EventId), ev] };
    }

    /// <summary>
    /// Counts with the permission engine, so whatever gives access counts: ownership, role defaults, grants and
    /// overrides, also those naming people of other groups.
    /// </summary>
    public Audience Count()
    {
        var groupsOf = new Dictionary<Guid, Dictionary<Guid, GroupRole>>();
        foreach (var (groupId, members) in Members)
        {
            foreach (var (userId, role) in members)
            {
                if (!groupsOf.TryGetValue(userId, out var groups))
                {
                    groupsOf[userId] = groups = [];
                }

                groups[groupId] = role;
            }
        }

        var principals = new Dictionary<Guid, PrincipalContext>();
        var editors = new HashSet<Guid>();
        var readers = new HashSet<Guid>();
        var calendars = new Dictionary<Guid, CalendarAcl>();
        foreach (var calendar in Calendars)
        {
            calendars[calendar.CalendarId] = calendar;
            foreach (var userId in People(calendar.Grants.Select(g => g.Principal).Prepend(calendar.Owner)))
            {
                var level = PermissionEngine.ResolveCalendarLevel(PrincipalOf(userId), calendar);
                Add(userId, level >= CalendarLevel.Contribute, level >= CalendarLevel.FreeBusy);
            }
        }

        foreach (var ev in Events)
        {
            if (!calendars.TryGetValue(ev.CalendarId, out var calendar))
            {
                continue;
            }

            foreach (var userId in People(ev.Overrides.Select(o => o.Principal)))
            {
                var level = PermissionEngine.ResolveLevel(PrincipalOf(userId), calendar, ev);
                Add(userId, level >= EventLevel.Edit, level >= EventLevel.FreeBusy);
            }
        }

        readers.ExceptWith(editors);
        return new(editors.Count, readers.Count);

        void Add(Guid userId, bool edits, bool sees)
        {
            if (edits)
            {
                editors.Add(userId);
            }
            else if (sees)
            {
                readers.Add(userId);
            }
        }

        PrincipalContext PrincipalOf(Guid userId)
        {
            if (!principals.TryGetValue(userId, out var principal))
            {
                principals[userId] = principal = PrincipalContext.ForUser(userId, groupsOf.GetValueOrDefault(userId));
            }

            return principal;
        }

        // Whom a rule could concern; the engine decides. Everyone and anonymous only ever restrict.
        IEnumerable<Guid> People(IEnumerable<Principal> rules) =>
            rules.SelectMany(rule => rule.Type switch
            {
                PrincipalType.User => [rule.Id!.Value],
                PrincipalType.Group => Members.GetValueOrDefault(rule.Id!.Value)?.Keys ?? [],
                _ => Enumerable.Empty<Guid>(),
            }).Distinct().Where(id => !editors.Contains(id));
    }
}
