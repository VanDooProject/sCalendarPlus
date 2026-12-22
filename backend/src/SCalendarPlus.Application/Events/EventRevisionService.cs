using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Events;

/// <summary>A revision with its content as a (not stored) event, and the name of who made it.</summary>
public sealed record EventRevisionView(EventRevision Revision, Event Content, string? ActorName);

/// <summary>The revisions of an event, newest first; <paramref name="Current"/> is the event as the actor sees it.</summary>
public sealed record EventRevisions(EventView Current, IReadOnlyList<EventRevisionView> Items);

/// <summary>
/// Earlier versions of an event (roadmap M8, plans.md "Restore previous event version"): listing and restoring need
/// <c>edit</c>, also for deleted events, which a restore brings back. Restoring needs a paid plan of the calendar's
/// owner (<c>402 feature_not_in_plan</c>). A restore is an ordinary change: a new revision, sync log, audit.
/// </summary>
public sealed class EventRevisionService(
    IAppDbContext db,
    EventService events,
    EventQueryService queries,
    EventWriter writer,
    IEventOverrideSource overrides,
    IEntitlementService entitlements,
    AudienceService audience,
    IUserDirectory users,
    AttendeeNotifier notifier,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>The <c>feature</c> member of <c>402 feature_not_in_plan</c>.</summary>
    public const string Feature = "event_restore";

    public async Task<EventRevisions> ListAsync(Guid actorId, Guid eventId, CancellationToken cancellationToken = default)
    {
        var current = await queries.GetAsync(actorId, eventId, includeDeleted: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (AccessPolicy.Check(current.Level, EventAction.Edit) != AccessCheck.Allowed)
        {
            throw EventErrors.InsufficientLevel(AccessPolicy.RequiredLevel(EventAction.Edit), current.Level);
        }

        var rows = await db.EventRevisions.AsNoTracking().Where(r => r.EventId == eventId)
            .OrderByDescending(r => r.Revision).ToListAsync(cancellationToken).ConfigureAwait(false);
        var names = await users.GetAsync([.. rows.Where(r => r.ActorUserId is not null).Select(r => r.ActorUserId!.Value).Distinct()], cancellationToken).ConfigureAwait(false);
        return new EventRevisions(current, [.. rows.Select(r => new EventRevisionView(
            r,
            Content(r),
            r.ActorUserId is { } id && names.TryGetValue(id, out var user) ? user.DisplayName : null))]);
    }

    /// <exception cref="AppException">
    /// <c>not_found</c> (event or revision), <c>insufficient_permission</c>, <c>precondition_failed</c>,
    /// <c>calendar_frozen</c>, <c>feature_not_in_plan</c>; for a deleted event also <c>uid_conflict</c> and
    /// <c>plan_limit_reached</c> (its permission overrides count again).
    /// </exception>
    public async Task<EventView> RestoreAsync(Guid actorId, Guid eventId, int revision, Action<EventView>? precondition = null, CancellationToken cancellationToken = default) =>
        await db.InTransactionAsync(async ct =>
        {
            var view = await events.RequireAsync(actorId, eventId, EventAction.Edit, precondition, includeDeleted: true, ct).ConfigureAwait(false);
            var ev = view.Event;
            var plan = await CalendarAudit.PlanSubjectAsync(db, view.Calendar, ct).ConfigureAwait(false);
            if ((await entitlements.GetAsync(plan, ct).ConfigureAwait(false)).Plan == Plan.Free)
            {
                throw new AppException(ErrorCodes.FeatureNotInPlan, "Restoring earlier versions of events needs the Pro plan.", new Dictionary<string, object?>(StringComparer.Ordinal) { ["feature"] = Feature });
            }

            var row = await db.EventRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.EventId == eventId && r.Revision == revision, ct).ConfigureAwait(false)
                ?? throw EventErrors.NotFound();
            if (!ev.IsDeleted && EventSnapshot.Serialize(ev) == EventSnapshot.Normalize(row.Snapshot))
            {
                return view;
            }

            var before = ev.IsDeleted ? null : EventAudit.State(ev);
            var old = EventNotice.Of(ev);
            old = old with { Cancelled = old.Cancelled || ev.IsDeleted }; // attendees were told so
            var now = clock.Now();
            var snapshot = EventSnapshot.Parse(row.Snapshot);
            var first = RegistrationDates.FirstOf(ev);
            snapshot.ApplyTo(ev);
            foreach (var exception in ev.Exceptions.ToList())
            {
                writer.RemoveException(ev, exception);
            }

            foreach (var exception in snapshot.ToExceptions(now))
            {
                writer.AddException(ev, exception);
            }

            ev.RefreshSeriesBounds();
            await RegistrationDates.FollowAsync(db, ev, first, ct).ConfigureAwait(false);
            if (ev.IsDeleted)
            {
                await EnsureCanReturnAsync(ev, plan, now, ct).ConfigureAwait(false);
                ev.DeletedAt = null;
            }

            ev.Sequence++;
            ev.UpdatedAt = now;
            await writer.ChangedAsync(ev, revision, ct).ConfigureAwait(false);
            audit.Record(EventAuditActions.Restored, EventAuditActions.ResourceType, ev.Id.ToString(), before, new RestoredState(EventAudit.State(ev), revision), plan.BillingOwnerId);
            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);

                // After the save: a deleted event has no audience.
                await notifier.ChangedAsync(actorId, ev.Id, old, EventNotice.Of(ev), cancellationToken: ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw EventErrors.Changed();
            }

            return await queries.ViewAsync(actorId, ev, view.Calendar, view.Acl, ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>A deleted event takes its UID and its place in the plan's events with overrides and editors again: these may be gone.</summary>
    private async Task EnsureCanReturnAsync(Event ev, PlanSubject plan, Instant now, CancellationToken cancellationToken)
    {
        if (ev.HasOverrides)
        {
            await db.LockAsync(plan.BillingOwnerId, cancellationToken).ConfigureAwait(false);
            var named = (await overrides.ForEventsAsync([ev.Id], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(ev.Id) ?? [];
            var active = await queries.ActiveEventsWithOverridesAsync(plan.BillingOwnerId, now, cancellationToken).ConfigureAwait(false);
            await entitlements.EnsureCanChangeEventOverridesAsync(
                plan,
                new OverrideUsage(active, PlanLimits.IsActive(ev.OccursUntil, now), 0, named.Count, OnlyRemovals: false),
                cancellationToken).ConfigureAwait(false);
            if (PlanLimits.IsActive(ev.OccursUntil, now))
            {
                await audience.EnsureEditorsAsync(plan, rules => rules.WithEvent(ev.ToAcl(named)), cancellationToken).ConfigureAwait(false);
            }
        }

        await db.LockAsync(ev.CalendarId, cancellationToken).ConfigureAwait(false); // the UID check of event creation takes the same lock
        if (await queries.UidTakenAsync(ev.CalendarId, ev.Uid, cancellationToken).ConfigureAwait(false))
        {
            throw EventErrors.UidConflict();
        }
    }

    private static Event Content(EventRevision row)
    {
        var snapshot = EventSnapshot.Parse(row.Snapshot);
        var content = new Event { Id = row.EventId };
        snapshot.ApplyTo(content);
        content.Exceptions = [.. snapshot.ToExceptions(row.CreatedAt)];
        return content;
    }

    private sealed record RestoredState(EventAudit.EventState Event, int Revision);
}
