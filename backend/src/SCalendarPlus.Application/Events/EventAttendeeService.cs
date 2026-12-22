using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Events;

/// <summary>An attendee with their display name.</summary>
public sealed record AttendeeView(EventAttendee Attendee, string DisplayName);

/// <summary>
/// Attendees and RSVP of internal users (permissions.md §4.6). Everyone with <c>read</c> sees the list; <c>edit</c>
/// invites people who can read the event already and withdraws invitations; inviting anyone else shares the event with
/// them (a <c>user → read</c> override), so it needs the right to change overrides and follows all rules of
/// <see cref="EventOverrideService.ReplaceAsync"/> (selection, external sharing, plan limits). Invited people answer
/// for the whole event, also in frozen calendars.
/// </summary>
public sealed class EventAttendeeService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    EventQueryService queries,
    EventOverrideService overrides,
    AccessFence fence,
    IUserDirectory users,
    AttendeeNotifier notifier,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>The attendees by name (<c>read</c>).</summary>
    public async Task<IReadOnlyList<AttendeeView>> ListAsync(Guid actorId, Guid eventId, CancellationToken cancellationToken = default)
    {
        Require(await queries.GetAsync(actorId, eventId, cancellationToken: cancellationToken).ConfigureAwait(false), EventAction.ViewDetails);
        var rows = await db.EventAttendees.AsNoTracking().Where(a => a.EventId == eventId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var people = await users.GetAsync([.. rows.Select(r => r.UserId)], cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(r => people.ContainsKey(r.UserId))
            .Select(r => new AttendeeView(r, people[r.UserId].DisplayName))
            .OrderBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Attendee.UserId)];
    }

    /// <summary>
    /// Invites <paramref name="userIds"/> (already invited ones are left as they are). Refusals: <c>404/403</c> (below
    /// <c>edit</c>), <c>403 insufficient_permission</c> with <c>required: manage</c> when someone cannot read the event
    /// and the actor may not change its overrides (the same answer for unknown ids), <c>409 calendar_frozen</c>, and
    /// the refusals of <see cref="EventOverrideService.ReplaceAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<AttendeeView>> InviteAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> userIds, bool optional, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        await db.InTransactionAsync(async ct =>
        {
            await FenceAsync(actorId, eventId, userIds, ct).ConfigureAwait(false);
            var view = await queries.GetAsync(actorId, eventId, cancellationToken: ct).ConfigureAwait(false);
            Require(view, EventAction.Edit);
            if (view.Calendar.FrozenAt is not null)
            {
                throw CalendarErrors.Frozen();
            }

            var invited = await db.EventAttendees.AsNoTracking().Where(a => a.EventId == eventId).Select(a => a.UserId).ToListAsync(ct).ConfigureAwait(false);
            var added = userIds.Distinct().Except(invited).ToList();
            if (added.Count == 0)
            {
                return true;
            }

            if (invited.Count + added.Count > EventAttendee.MaxPerEvent)
            {
                throw Validation.Failed("userIds", $"An event has at most {EventAttendee.MaxPerEvent} attendees.");
            }

            var shared = await ShareAsync(actorId, view, added, ct).ConfigureAwait(false);
            var now = clock.Now();
            foreach (var userId in added)
            {
                db.EventAttendees.Add(new EventAttendee
                {
                    EventId = eventId,
                    UserId = userId,
                    Optional = optional,
                    SharedByInvite = shared.Contains(userId),
                    InvitedBy = actorId,
                    InvitedAt = now,
                });
            }

            await notifier.InvitedAsync(actorId, view.Event, added, ct).ConfigureAwait(false);
            await RecordAsync(view, EventAuditActions.AttendeesInvited, null, new AttendeesState(added), ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        return await ListAsync(actorId, eventId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Withdraws an invitation (<c>edit</c>), or leaves the event's attendees (the invited person). Access that came
    /// with the invitation ends when someone who may change the event's overrides withdraws it; otherwise it stays.
    /// </summary>
    public async Task RemoveAsync(Guid actorId, Guid eventId, Guid userId, CancellationToken cancellationToken = default)
    {
        await db.InTransactionAsync(async ct =>
        {
            await FenceAsync(actorId, eventId, [userId], ct).ConfigureAwait(false);
            var view = await queries.GetAsync(actorId, eventId, cancellationToken: ct).ConfigureAwait(false);
            Require(view, actorId == userId ? EventAction.ViewDetails : EventAction.Edit);
            var attendee = await db.EventAttendees.SingleOrDefaultAsync(a => a.EventId == eventId && a.UserId == userId, ct).ConfigureAwait(false)
                ?? throw NotInvited();
            if (attendee.SharedByInvite && AccessPolicy.Check(view.Level, EventAction.ChangeOverrides) == AccessCheck.Allowed)
            {
                await UnshareAsync(actorId, eventId, userId, ct).ConfigureAwait(false);
            }

            db.EventAttendees.Remove(attendee);
            await RecordAsync(view, EventAuditActions.AttendeeRemoved, new AttendeesState([userId]), null, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The actor's answer; <c>404</c> when they are not invited (or do not see the event).</summary>
    public async Task<IReadOnlyList<AttendeeView>> RespondAsync(Guid actorId, Guid eventId, AttendeeStatus response, CancellationToken cancellationToken = default)
    {
        Require(await queries.GetAsync(actorId, eventId, cancellationToken: cancellationToken).ConfigureAwait(false), EventAction.ViewDetails);
        var now = clock.Now();
        var updated = await db.EventAttendees.Where(a => a.EventId == eventId && a.UserId == actorId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, response).SetProperty(a => a.RespondedAt, now), cancellationToken).ConfigureAwait(false);
        return updated == 0 ? throw NotInvited() : await ListAsync(actorId, eventId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Before the levels are read: locks the attendee list and override set, and everything that carries access to the
    /// event, exclusively because the invitation may share or unshare it (<see cref="AccessFence"/>). Covers all rows
    /// <see cref="EventOverrideService.ReplaceAsync"/> locks later, which keeps the lock order.
    /// </summary>
    private async Task FenceAsync(Guid actorId, Guid eventId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        await db.LockAsync(eventId, cancellationToken).ConfigureAwait(false);
        await fence.ForChangeAsync([await queries.CalendarOfAsync(eventId, cancellationToken).ConfigureAwait(false)], [], [], cancellationToken).ConfigureAwait(false);
        var (namedGroups, namedUsers) = AccessFence.IdsOf((await CurrentOverridesAsync(eventId, cancellationToken).ConfigureAwait(false)).Select(o => o.Principal));
        await fence.ForChangeAsync([], namedGroups, [actorId, .. namedUsers, .. userIds], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gives those of <paramref name="userIds"/> who cannot read the event a <c>read</c> override. Returns the people
    /// who had no entry before (withdrawing their invitation removes it; a raised entry stays, since the restriction it
    /// replaced is not remembered).
    /// </summary>
    private async Task<IReadOnlySet<Guid>> ShareAsync(Guid actorId, EventView view, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var current = await CurrentOverridesAsync(view.Event.Id, cancellationToken).ConfigureAwait(false);
        var principals = await calendars.PrincipalsAsync(userIds, cancellationToken).ConfigureAwait(false);
        var acl = view.Event.ToAcl(current);
        var outsiders = userIds.Where(id => PermissionEngine.ResolveLevel(principals[id], view.Acl, acl) < EventLevel.Read).ToHashSet();
        if (outsiders.Count == 0)
        {
            return outsiders;
        }

        Require(view, EventAction.ChangeOverrides);
        var named = current.Where(o => o.Principal.Type == PrincipalType.User).Select(o => o.Principal.Id!.Value).ToHashSet();
        var kept = current.Where(o => o.Principal.Type != PrincipalType.User || !outsiders.Contains(o.Principal.Id!.Value));
        await overrides.ReplaceAsync(
            actorId,
            view.Event.Id,
            [.. kept, .. outsiders.Select(id => new EventOverride(Principal.User(id), EventLevel.Read))],
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return outsiders.Where(id => !named.Contains(id)).ToHashSet();
    }

    /// <summary>Removes the <c>read</c> override an invitation added, unless it was changed since or the actor may not remove it.</summary>
    private async Task UnshareAsync(Guid actorId, Guid eventId, Guid userId, CancellationToken cancellationToken)
    {
        var current = await CurrentOverridesAsync(eventId, cancellationToken).ConfigureAwait(false);
        var share = new EventOverride(Principal.User(userId), EventLevel.Read);
        if (!current.Contains(share))
        {
            return;
        }

        try
        {
            await overrides.ReplaceAsync(actorId, eventId, [.. current.Where(o => o != share)], cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (AppException e) when (e.Code == ErrorCodes.ExternalSharingNotAllowed)
        {
            // A group share would decide for them instead (OverridePolicy): a creator without external rights leaves it.
        }
    }

    private async Task<List<EventOverride>> CurrentOverridesAsync(Guid eventId, CancellationToken cancellationToken) =>
        [.. (await db.EventOverrides.AsNoTracking().Where(o => o.EventId == eventId).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(o => o.ToOverride())];

    private async Task RecordAsync(EventView view, string action, AttendeesState? before, AttendeesState? after, CancellationToken cancellationToken) =>
        audit.Record(action, EventAuditActions.ResourceType, view.Event.Id.ToString(), before, after, await CalendarAudit.BillingSubjectAsync(db, view.Calendar, cancellationToken).ConfigureAwait(false));

    private static void Require(EventView view, EventAction action)
    {
        if (AccessPolicy.Check(view.Level, action) != AccessCheck.Allowed)
        {
            throw EventErrors.InsufficientLevel(AccessPolicy.RequiredLevel(action), view.Level);
        }
    }

    private static AppException NotInvited() => new(ErrorCodes.NotFound, "This person is not invited to the event.");

    private sealed record AttendeesState(IReadOnlyList<Guid> UserIds);
}
