using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Groups;

namespace SCalendarPlus.Application.Entitlements;

/// <summary>
/// Counts who can edit and who can only read what a plan subject pays for (docs/product/plans.md "Seat definition"),
/// and enforces the editors limit of Free and Pro. Team has none: it is charged per seat (<c>SeatSync</c>).
/// </summary>
public sealed class AudienceService(IAppDbContext db, EventQueryService events, IEntitlementService entitlements, IClock clock)
{
    public async Task<Audience> CountAsync(Guid subjectId, CancellationToken cancellationToken = default) =>
        (await LoadAsync(subjectId, cancellationToken).ConfigureAwait(false)).Count();

    /// <summary>
    /// Before a change that may let more people edit: <paramref name="change"/> applies it to the current rules.
    /// Only the calendars of <paramref name="subject"/> count: joining a group is not refused because somebody else
    /// shared a calendar with that group. Two changes at the same moment may both pass; the next one is refused.
    /// </summary>
    /// <exception cref="Errors.AppException"><c>402 plan_limit_reached</c> with <c>key: editors</c>.</exception>
    public async Task EnsureEditorsAsync(PlanSubject subject, Func<AudienceRules, AudienceRules> change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var plan = await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false);
        if (plan.Limits.Editors is null)
        {
            return;
        }

        var rules = await LoadAsync(subject.BillingOwnerId, cancellationToken).ConfigureAwait(false);
        var before = rules.Count().Editors;
        var after = (await WithMembersAsync(change(rules), cancellationToken).ConfigureAwait(false)).Count().Editors;
        if (PlanLimits.CheckAdd(PlanLimit.Editors, plan.Limits.Editors, before, after - before) is { } exceeded)
        {
            throw EntitlementErrors.LimitReached(plan, exceeded);
        }
    }

    private async Task<AudienceRules> LoadAsync(Guid subjectId, CancellationToken cancellationToken)
    {
        var calendars = await db.CalendarsBilledTo(subjectId).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var calendarIds = calendars.Select(c => c.Id).ToList();
        var grants = (await db.CalendarGrants.AsNoTracking().Where(g => calendarIds.Contains(g.CalendarId))
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(g => g.CalendarId);
        var calendarAcls = calendars.Select(c => c.ToAcl(grants[c.Id])).ToList();
        var eventAcls = await events.ActiveOverrideAclsAsync(subjectId, clock.GetCurrentInstant(), cancellationToken).ConfigureAwait(false);

        return await WithMembersAsync(
            new(calendarAcls, eventAcls, new Dictionary<Guid, IReadOnlyDictionary<Guid, GroupRole>>()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds the members of groups the rules name but do not have yet, such as a group that gets its first calendar.</summary>
    private async Task<AudienceRules> WithMembersAsync(AudienceRules rules, CancellationToken cancellationToken)
    {
        var missing = rules.GroupIds.Where(id => !rules.Members.ContainsKey(id)).ToList();
        if (missing.Count == 0)
        {
            return rules;
        }

        var loaded = await db.GroupMembers.AsNoTracking().Where(m => missing.Contains(m.GroupId))
            .Select(m => new { m.GroupId, m.UserId, m.Role }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var members = new Dictionary<Guid, IReadOnlyDictionary<Guid, GroupRole>>(rules.Members);
        foreach (var group in loaded.GroupBy(m => m.GroupId))
        {
            members[group.Key] = group.ToDictionary(m => m.UserId, m => m.Role);
        }

        return rules with { Members = members };
    }
}
