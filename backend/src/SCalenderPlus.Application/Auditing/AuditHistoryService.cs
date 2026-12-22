using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Groups;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Auditing;

/// <param name="Field">Path in the snapshot, e.g. <c>title</c> or <c>times.start</c>.</param>
/// <param name="Before">Null: was not set.</param>
/// <param name="After">Null: is not set any more. Equal to <paramref name="Before"/>: whom or what the change is about.</param>
public sealed record FieldChange(string Field, string? Before, string? After);

/// <param name="Title">Name of the event, calendar or group at that time, if known.</param>
/// <param name="ActorName">Null for the system and for deleted accounts.</param>
/// <param name="Changes">Empty for creations and deletions.</param>
public sealed record HistoryEntry(AuditEntry Entry, string? Title, string? ActorName, IReadOnlyList<FieldChange> Changes);

/// <param name="Names">Users and groups whose ids occur in the changes.</param>
/// <param name="Plan">The plan that governs the resource; its <c>HistoryDays</c> limit how far back the entries go.</param>
/// <param name="BilledToActor">The caller's own plan governs it, so they could upgrade.</param>
public sealed record History(Page<HistoryEntry> Entries, IReadOnlyDictionary<Guid, string> Names, PlanEntitlements Plan, bool BilledToActor);

/// <summary>
/// Who changed what (<c>GET /audit</c>, docs/product/plans.md "Event history"): from the audit log, as far back as
/// the plan of the resource's owner allows. Only for those who manage the resource: calendars (with their events,
/// deleted ones included) from level <c>manage</c>, single events from event level <c>manage</c>, groups for admins
/// and owners. They see everything in it anyway; an event's time in a former calendar is left out.
/// </summary>
public sealed partial class AuditHistoryService(
    IAppDbContext db,
    IAuditStore store,
    CalendarAccessLoader calendars,
    EventQueryService events,
    IUserDirectory users,
    IEntitlementService entitlements,
    IClock clock)
{
    /// <summary>A restored event's snapshot has the event below this path, next to the number of its revision.</summary>
    private const string RestoredEvent = "event.";

    /// <summary>Say nothing to a reader, or only repeat the action.</summary>
    private static readonly HashSet<string> _internalFields = new(StringComparer.Ordinal) { "uid", "calendarId", "grantId", "inviteId", "id", "replacedBy", "revokedAt", "seriesId", "newEventId", "frozen", "revision" };

    /// <summary>Whom or what a change is about: listed even though it stays the same.</summary>
    private static readonly HashSet<string> _subjectFields = new(StringComparer.Ordinal) { "userId", "principal", "recurrenceId" };

    /// <summary>Their snapshot is the whole resource, not a change.</summary>
    private static readonly HashSet<string> _wholeResource = new(StringComparer.Ordinal)
    {
        EventAuditActions.Created, EventAuditActions.Deleted,
        CalendarAuditActions.Created, CalendarAuditActions.Deleted,
        GroupAuditActions.Created, GroupAuditActions.Deleted,
    };

    /// <exception cref="Errors.AppException"><c>validation_failed</c> (unknown type), <c>not_found</c>, <c>insufficient_permission</c>.</exception>
    public async Task<History> GetAsync(Guid actorId, string? resourceType, Guid resourceId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var (subject, eventIds) = resourceType switch
        {
            CalendarAuditActions.ResourceType => (await CalendarAsync(actorId, resourceId, cancellationToken).ConfigureAwait(false), events.IdsInCalendar(resourceId)),
            EventAuditActions.ResourceType => (await EventAsync(actorId, resourceId, cancellationToken).ConfigureAwait(false), null),
            GroupAuditActions.ResourceType => (await GroupAsync(actorId, resourceId, cancellationToken).ConfigureAwait(false), null),
            _ => throw Validation.Failed("resourceType", "Use calendar, event or group."),
        };

        var plan = await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false);
        Instant? since = plan.Limits.HistoryDays is { } days ? clock.GetCurrentInstant() - Duration.FromDays(days) : null;
        var entries = await store.ListAsync(new AuditFilter(resourceType, resourceId, since, eventIds), page, cancellationToken).ConfigureAwait(false);

        var changes = entries.Items.ToDictionary(e => e.Id, Changes);
        var actorIds = entries.Items.Select(e => e.ActorUserId).OfType<Guid>();
        var mentioned = changes.Values.SelectMany(c => c).SelectMany(c => Ids(c.Before).Concat(Ids(c.After))).ToHashSet();
        var people = await users.GetAsync([.. actorIds.Concat(mentioned).Distinct()], cancellationToken).ConfigureAwait(false);
        var groupNames = await db.Groups.AsNoTracking().Where(g => mentioned.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, cancellationToken).ConfigureAwait(false);
        var titles = await TitlesAsync(entries.Items, cancellationToken).ConfigureAwait(false);

        return new History(
            new Page<HistoryEntry>(
                [.. entries.Items.Select(e => new HistoryEntry(e, titles.GetValueOrDefault(e.Id), e.ActorUserId is { } id ? people.GetValueOrDefault(id)?.DisplayName : null, changes[e.Id]))],
                entries.NextCursor),
            mentioned.Select(id => (Id: id, Name: people.GetValueOrDefault(id)?.DisplayName ?? groupNames.GetValueOrDefault(id)))
                .Where(n => n.Name is not null).ToDictionary(n => n.Id, n => n.Name!),
            plan,
            subject.BillingOwnerId == actorId);
    }

    private async Task<PlanSubject> CalendarAsync(Guid actorId, Guid calendarId, CancellationToken cancellationToken)
    {
        var access = await calendars.RequireAsync(actorId, calendarId, CalendarAction.UpdateSettings, cancellationToken: cancellationToken).ConfigureAwait(false);
        return await CalendarAudit.PlanSubjectAsync(db, access.Calendar, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PlanSubject> EventAsync(Guid actorId, Guid eventId, CancellationToken cancellationToken)
    {
        var view = await events.GetAsync(actorId, eventId, cancellationToken: cancellationToken).ConfigureAwait(false);
        return view.Level >= EventLevel.Manage
            ? await CalendarAudit.PlanSubjectAsync(db, view.Calendar, cancellationToken).ConfigureAwait(false)
            : throw EventErrors.InsufficientLevel(EventLevel.Manage, view.Level);
    }

    private async Task<PlanSubject> GroupAsync(Guid actorId, Guid groupId, CancellationToken cancellationToken)
    {
        var membership = await db.GroupMembers.AsNoTracking()
            .SingleOrDefaultAsync(m => m.GroupId == groupId && m.UserId == actorId, cancellationToken).ConfigureAwait(false)
            ?? throw GroupErrors.GroupNotFound();
        if (!GroupPolicy.Allows(membership.Role, GroupAction.Update))
        {
            throw GroupErrors.InsufficientRole(GroupPolicy.RequiredRole(GroupAction.Update), membership.Role);
        }

        return PlanSubject.Group(groupId, await db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.OrganizationId ?? g.OwnerUserId).SingleAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>By entry: from its snapshot, else (e.g. changed overrides) the event's title now.</summary>
    private async Task<Dictionary<Guid, string>> TitlesAsync(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken)
    {
        var titles = new Dictionary<Guid, string>();
        var missing = new List<(Guid EntryId, Guid EventId)>();
        foreach (var entry in entries)
        {
            if ((Title(entry.After) ?? Title(entry.Before)) is { } title)
            {
                titles[entry.Id] = title;
            }
            else if (entry.ResourceType == EventAuditActions.ResourceType)
            {
                missing.Add((entry.Id, Guid.Parse(entry.ResourceId)));
            }
        }

        if (missing.Count > 0)
        {
            var current = (await events.ForLifecycleAsync([.. missing.Select(m => m.EventId).Distinct()], cancellationToken: cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id, e => e.Title);
            foreach (var (entryId, eventId) in missing)
            {
                if (current.TryGetValue(eventId, out var title))
                {
                    titles[entryId] = title;
                }
            }
        }

        return titles;
    }

    private static string? Title(string? snapshot)
    {
        var fields = Flatten(snapshot);
        return fields.GetValueOrDefault("title") ?? fields.GetValueOrDefault("event.title") ?? fields.GetValueOrDefault("name");
    }

    private static List<FieldChange> Changes(AuditEntry entry)
    {
        if (_wholeResource.Contains(entry.Action))
        {
            return [];
        }

        var before = Flatten(entry.Before);
        var after = Flatten(entry.After);
        if (entry.Action == EventAuditActions.Restored)
        {
            if (before.Count == 0)
            {
                return []; // it was deleted: the whole event is back
            }

            after = after.ToDictionary(f => f.Key.StartsWith(RestoredEvent, StringComparison.Ordinal) ? f.Key[RestoredEvent.Length..] : f.Key, f => f.Value, StringComparer.Ordinal);
        }

        return [.. after.Keys.Concat(before.Keys).Distinct(StringComparer.Ordinal)
            .Where(field => !_internalFields.Contains(field))
            .Select(field => new FieldChange(field, before.GetValueOrDefault(field), after.GetValueOrDefault(field)))
            .Where(change => change.Before != change.After || _subjectFields.Contains(change.Field))];
    }

    /// <summary>The values of a snapshot by path; nulls and empty texts are left out, lists are joined by line breaks.</summary>
    private static Dictionary<string, string> Flatten(string? json)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json is not null)
        {
            using var document = JsonDocument.Parse(json);
            Add(document.RootElement, string.Empty);
        }

        return fields;

        void Add(JsonElement value, string path)
        {
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                {
                    Add(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}");
                }
            }
            else if (Text(value) is { Length: > 0 } text)
            {
                fields[path] = text;
            }
        }
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Array => string.Join('\n', value.EnumerateArray().Select(Text)),
        _ => value.GetRawText(),
    };

    private static IEnumerable<Guid> Ids(string? text) =>
        text is null ? [] : UuidPattern().Matches(text).Select(m => Guid.Parse(m.Value));

    [GeneratedRegex("[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex UuidPattern();
}
