using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Feeds;
using SCalendarPlus.Application.Import;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Entitlements;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Feeds;
using SCalendarPlus.Core.Permissions;
using Calendar = SCalendarPlus.Core.Calendars.Calendar;

namespace SCalendarPlus.Application.CalDav;

/// <summary>
/// A calendar collection as the user sees it: one of their visible calendars, or "Shared with me"
/// (<see cref="Calendar"/> null): events shared with them through overrides of calendars they cannot see.
/// </summary>
/// <param name="Id">The path segment: the calendar id, or <see cref="CalDavService.SharedId"/>.</param>
/// <param name="CTag">Changes whenever anything in the collection may have changed for this user.</param>
/// <param name="SyncToken">The token of RFC 6578; null for "Shared with me", which has no sync log of its own.</param>
/// <param name="CanAdd">New events may be put here (level ≥ <c>contribute</c>, not frozen, plan allows writing).</param>
/// <param name="CanEdit">Everything here may be edited (level ≥ <c>edit</c> …); otherwise single events decide.</param>
public sealed record CalDavCalendar(
    string Id,
    Calendar? Calendar,
    string Name,
    string? Description,
    string Color,
    string TimeZone,
    string CTag,
    string? SyncToken,
    bool CanAdd,
    bool CanEdit);

/// <summary>An event as a calendar object resource of a collection.</summary>
/// <param name="Name">The last path segment (decoded).</param>
/// <param name="CanEdit">The user may change and delete it (event level ≥ <c>edit</c>, not frozen, plan allows writing).</param>
public sealed record CalDavObject(string Name, EventView View, string Text, string ETag, bool CanEdit);

/// <summary>What changed since a sync token: objects to fetch, names that are gone, and the new token.</summary>
public sealed record CalDavChanges(IReadOnlyList<CalDavObject> Changed, IReadOnlyList<string> Removed, string SyncToken);

/// <summary>Conditional request headers of a write.</summary>
/// <param name="IfMatch"><c>If-Match</c> as sent (entity tags or <c>*</c>); null without.</param>
/// <param name="IfNoneMatch"><c>If-None-Match: *</c>: only create.</param>
public sealed record CalDavConditions(string? IfMatch = null, bool IfNoneMatch = false);

/// <summary>
/// The CalDAV server's view of calendars and events (ical-caldav.md §3), independent of HTTP and XML. Everything is
/// resolved by the permission engine per event, like the api and the feeds; the projection is the feeds'
/// (<see cref="FeedRenderer.RenderObject"/>): <c>none</c> is not there, <c>free_busy</c> has no details, <c>read</c>
/// has a "read-only" footer in the description. Editable events carry no marker, because clients send the text back
/// when they save.
/// </summary>
public sealed class CalDavService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    EventQueryService queries,
    EventService events,
    EventIcsService ics,
    EventMoveService moves,
    IEntitlementService entitlements,
    IUserDirectory users,
    IOptions<AppOptions> app,
    IOptions<BrandOptions> brand,
    IClock clock)
{
    /// <summary>Path segment of the "Shared with me" collection.</summary>
    public const string SharedId = "shared";

    /// <summary>Largest object accepted by <see cref="PutAsync"/> (bytes; advertised as <c>max-resource-size</c>).</summary>
    public const int MaxResourceSize = 1024 * 1024;

    /// <summary>Most events of a collection (the latest ending ones); far beyond what clients handle well.</summary>
    public const int MaxObjects = 20_000;

    /// <summary>Tokens older than this are refused, so clients start over (the sync log is kept for 90 days).</summary>
    private static readonly Duration _maxTokenAge = Duration.FromDays(60);

    /// <summary>
    /// Sequence numbers are drawn before their transaction commits, so a change with a lower number can become visible
    /// after a token was issued. Changes logged this shortly before the token are reported again (clients compare ETags).
    /// </summary>
    private static readonly Duration _tokenOverlap = Duration.FromMinutes(2);

    private const string TokenPrefix = "urn:scalenderplus:sync:";

    private static readonly Instant _beginning = Instant.FromUtc(1, 1, 1, 0, 0);

    /// <summary>The user's display name and email (principal properties).</summary>
    public async Task<UserSummary?> UserAsync(Guid userId, CancellationToken cancellationToken = default) =>
        (await users.GetAsync([userId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(userId);

    /// <summary>Every calendar the user sees, plus "Shared with me" when there is something in it.</summary>
    public async Task<IReadOnlyList<CalDavCalendar>> CollectionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var owner = await OwnerAsync(userId, cancellationToken).ConfigureAwait(false);
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, cancellationToken: cancellationToken).ConfigureAwait(false);
        var result = new List<CalDavCalendar>();
        foreach (var (calendar, acl, level) in visible)
        {
            result.Add(await CollectionAsync(owner, principal, calendar, acl, level, cancellationToken).ConfigureAwait(false));
        }

        var shared = await SharedCollectionAsync(owner, cancellationToken).ConfigureAwait(false);
        if (shared.Objects.Count > 0)
        {
            result.Add(shared.Collection);
        }

        return result;
    }

    /// <summary>One collection; null when it does not exist or the user does not see it.</summary>
    public async Task<CalDavCalendar?> FindCollectionAsync(Guid userId, string id, CancellationToken cancellationToken = default)
    {
        var owner = await OwnerAsync(userId, cancellationToken).ConfigureAwait(false);
        if (id == SharedId)
        {
            return (await SharedCollectionAsync(owner, cancellationToken).ConfigureAwait(false)).Collection;
        }

        if (!Guid.TryParse(id, out var calendarId))
        {
            return null;
        }

        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, [calendarId], cancellationToken).ConfigureAwait(false);
        return visible is [var (calendar, acl, level)]
            ? await CollectionAsync(owner, principal, calendar, acl, level, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>The objects of a collection, optionally only those with an occurrence in <c>[from, to)</c>.</summary>
    public async Task<IReadOnlyList<CalDavObject>> ObjectsAsync(Guid userId, CalDavCalendar collection, Instant? from = null, Instant? to = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var views = await ViewsAsync(userId, collection.Calendar?.Id, from, cancellationToken).ConfigureAwait(false);
        if (from is not null || to is not null)
        {
            var (start, end) = (from ?? _beginning, to ?? Instant.FromUtc(9998, 12, 31, 0, 0));
            views = [.. views.Where(v => v.Event.IsSeries
                ? v.Event.Occurrences(start, end, max: 1).Items.Any(o => EventVisibility.Effective(v.Level, o.Transparency) != EventLevel.None)
                : v.Event.Times.Overlaps(start, end, null))];
        }

        return await RenderAsync(userId, collection.Calendar?.Id, views, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The objects with these names that exist and that the user sees.</summary>
    public async Task<IReadOnlyList<CalDavObject>> FindObjectsAsync(Guid userId, CalDavCalendar collection, IReadOnlyCollection<string> names, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(names);
        var calendarId = collection.Calendar?.Id;
        var ids = await ResolveNamesAsync(calendarId, names, cancellationToken).ConfigureAwait(false);
        return await VisibleAsync(userId, calendarId, [.. ids.Values], cancellationToken).ConfigureAwait(false) is { Count: > 0 } views
            ? await RenderAsync(userId, calendarId, views, cancellationToken).ConfigureAwait(false)
            : [];
    }

    /// <summary>
    /// The changes of a collection since <paramref name="token"/> (null: everything), or null when the token cannot be
    /// used: unknown, too old, or the user's rights on the whole calendar changed meanwhile (any event may have
    /// appeared or gone), so the client must start over. An event the user can no longer see is reported as removed
    /// when it was deleted, moved away, turned "free" for a busy-only viewer or its permissions changed; other changes
    /// of events hidden from them are not mentioned.
    /// </summary>
    public async Task<CalDavChanges?> ChangesAsync(Guid userId, CalDavCalendar collection, string? token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection.Calendar is not { } calendar || collection.SyncToken is not { } current)
        {
            return null;
        }

        if (string.IsNullOrEmpty(token))
        {
            return new CalDavChanges(await ObjectsAsync(userId, collection, cancellationToken: cancellationToken).ConfigureAwait(false), [], current);
        }

        if (ParseToken(token) is not { } since || since.State != ParseToken(current)!.Value.State || since.At < clock.Now() - _maxTokenAge)
        {
            return null;
        }

        var overlap = since.At - _tokenOverlap;
        var log = await db.CalendarChanges.AsNoTracking()
            .Where(c => c.CalendarId == calendar.Id && (c.Seq > since.Seq || c.At >= overlap))
            .Select(c => new { c.EventId, c.Change }).Distinct()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = log.Select(c => c.EventId).Distinct().ToList();
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var (views, free) = await queries.ByIdsAsync(principal, ids, cancellationToken).ConfigureAwait(false);
        var here = views.Where(v => v.Event.CalendarId == calendar.Id).ToList();
        var present = here.Select(v => v.Event.Id).ToHashSet();
        var gone = log.Where(c => !present.Contains(c.EventId) && (c.Change != CalendarChangeKind.Upsert || free.Contains(c.EventId)))
            .Select(c => c.EventId).Distinct().ToList();
        var names = await NamesAsync(calendar.Id, gone, cancellationToken).ConfigureAwait(false);
        return new CalDavChanges(
            await RenderAsync(userId, calendar.Id, here, cancellationToken).ConfigureAwait(false),
            [.. gone.Select(id => names.GetValueOrDefault(id) ?? DefaultName(id))],
            current);
    }

    /// <summary>Creates (true) or replaces (false) the object <paramref name="name"/>.</summary>
    /// <exception cref="AppException">
    /// <c>not_found</c> (collection), <c>insufficient_permission</c>, <c>feature_not_in_plan</c>, <c>calendar_frozen</c>,
    /// <c>precondition_failed</c>, <c>ics_invalid</c>, <c>uid_conflict</c>.
    /// </exception>
    public async Task<bool> PutAsync(Guid userId, string collectionId, string name, string text, CalDavConditions conditions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(conditions);
        var collection = await RequireCollectionAsync(userId, collectionId, cancellationToken).ConfigureAwait(false);
        if (await FindAsync(userId, collection, name, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            if (conditions.IfNoneMatch)
            {
                throw PreconditionFailed();
            }

            await EnsurePlanAsync(existing.View.Calendar, cancellationToken).ConfigureAwait(false);
            if (!existing.CanEdit)
            {
                // Before looking at the content: whatever a client sends for an event it may not edit is refused.
                await db.InTransactionAsync(ct => events.RequireAsync(userId, existing.View.Event.Id, EventAction.Edit, null, ct), cancellationToken).ConfigureAwait(false);
            }

            CheckMatch(conditions, existing.ETag);
            var source = ics.Read(text, Zone(existing.View.Calendar), existing.View.Calendar.Id, userId);
            await ics.ReplaceAsync(
                userId,
                existing.View.Event.Id,
                source,
                current =>
                {
                    if (current.Event.Version != existing.View.Event.Version)
                    {
                        throw PreconditionFailed(); // changed since the ETag was computed
                    }

                    if (source.Uid != existing.View.Event.Uid && source.Uid != Event.NativeUid(existing.View.Event.Id) && source.Event.Uid != existing.View.Event.Uid)
                    {
                        throw EventErrors.UidConflict(); // another event must not take this one's place
                    }
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (conditions.IfMatch is not null)
        {
            throw PreconditionFailed();
        }

        if (collection.Calendar is not { } calendar)
        {
            throw new AppException(ErrorCodes.InsufficientPermission, "New events cannot be added to \"Shared with me\". Add them to one of your calendars.");
        }

        if (name.Length > CalDavResource.NameMaxLength || name.Any(char.IsControl))
        {
            throw Validation.Failed("name", "The resource name is too long.");
        }

        // The name of an event the user cannot see is refused without saying why.
        if ((await ResolveNamesAsync(calendar.Id, [name], cancellationToken).ConfigureAwait(false)).TryGetValue(name, out var hidden)
            && await queries.IsLiveInAsync(hidden, calendar.Id, cancellationToken).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.InsufficientPermission, "This name cannot be used.");
        }

        await calendars.RequireAsync(userId, calendar.Id, CalendarAction.CreateEvent, cancellationToken: cancellationToken).ConfigureAwait(false);
        await EnsurePlanAsync(calendar, cancellationToken).ConfigureAwait(false);
        var created = ics.Read(text, Zone(calendar), calendar.Id, userId);
        await db.InTransactionAsync(async ct =>
        {
            // The name may still belong to a deleted event.
            await db.CalDavResources.Where(r => r.CalendarId == calendar.Id && r.Name == name).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            await ics.CreateAsync(
                userId,
                created,
                ev => db.CalDavResources.Add(new CalDavResource { EventId = ev.Id, CalendarId = calendar.Id, Name = name }),
                ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes the object (event level ≥ <c>edit</c>).</summary>
    public async Task DeleteAsync(Guid userId, string collectionId, string name, CalDavConditions conditions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var collection = await RequireCollectionAsync(userId, collectionId, cancellationToken).ConfigureAwait(false);
        var existing = await FindAsync(userId, collection, name, cancellationToken).ConfigureAwait(false) ?? throw EventErrors.NotFound();
        await EnsurePlanAsync(existing.View.Calendar, cancellationToken).ConfigureAwait(false);
        CheckMatch(conditions, existing.ETag);
        await events.DeleteAsync(userId, existing.View.Event.Id, current =>
        {
            if (conditions.IfMatch is not null && current.Event.Version != existing.View.Event.Version)
            {
                throw PreconditionFailed();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the object to another calendar, keeping its overrides (<see cref="EventMoveService"/>: event level
    /// <c>manage</c>, <c>contribute</c> on the target). An existing target is never overwritten.
    /// </summary>
    public async Task MoveAsync(Guid userId, string collectionId, string name, string targetCollectionId, string targetName, CalDavConditions conditions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetName);
        ArgumentNullException.ThrowIfNull(conditions);
        var collection = await RequireCollectionAsync(userId, collectionId, cancellationToken).ConfigureAwait(false);
        var target = await RequireCollectionAsync(userId, targetCollectionId, cancellationToken).ConfigureAwait(false);
        var existing = await FindAsync(userId, collection, name, cancellationToken).ConfigureAwait(false) ?? throw EventErrors.NotFound();
        if (target.Calendar is not { } calendar || targetName.Length > CalDavResource.NameMaxLength)
        {
            throw new AppException(ErrorCodes.InsufficientPermission, "Events can only be moved to one of your calendars.");
        }

        if ((await ResolveNamesAsync(calendar.Id, [targetName], cancellationToken).ConfigureAwait(false)).TryGetValue(targetName, out var taken)
            && await queries.IsLiveInAsync(taken, calendar.Id, cancellationToken).ConfigureAwait(false))
        {
            throw PreconditionFailed();
        }

        await EnsurePlanAsync(existing.View.Calendar, cancellationToken).ConfigureAwait(false);
        await EnsurePlanAsync(calendar, cancellationToken).ConfigureAwait(false);
        var eventId = existing.View.Event.Id;
        await db.InTransactionAsync(async ct =>
        {
            CheckMatch(conditions, existing.ETag);
            await moves.MoveAsync(userId, eventId, calendar.Id, cancellationToken: ct).ConfigureAwait(false);
            await db.CalDavResources.Where(r => r.EventId == eventId || (r.CalendarId == calendar.Id && r.Name == targetName)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            db.CalDavResources.Add(new CalDavResource { EventId = eventId, CalendarId = calendar.Id, Name = targetName });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string DefaultName(Guid eventId) => $"{eventId}.ics";

    private static DateTimeZone Zone(Calendar calendar) => DateTimeZoneProviders.Tzdb.GetZoneOrNull(calendar.DefaultTimeZone) ?? DateTimeZone.Utc;

    private static AppException PreconditionFailed() => new(ErrorCodes.PreconditionFailed, "The event was changed meanwhile, or exists already.");

    private static void CheckMatch(CalDavConditions conditions, string etag)
    {
        if (conditions.IfMatch is { } ifMatch
            && !ifMatch.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(t => t == "*" || t == etag))
        {
            throw PreconditionFailed();
        }
    }

    private async Task<FeedOwner> OwnerAsync(Guid userId, CancellationToken cancellationToken) =>
        await users.FeedOwnerAsync(userId, cancellationToken).ConfigureAwait(false) ?? throw new AppException(ErrorCodes.NotFound, "Account not found.");

    private async Task<CalDavCalendar> RequireCollectionAsync(Guid userId, string id, CancellationToken cancellationToken) =>
        await FindCollectionAsync(userId, id, cancellationToken).ConfigureAwait(false) ?? throw CalendarErrors.CalendarNotFound();

    private async Task<CalDavObject?> FindAsync(Guid userId, CalDavCalendar collection, string name, CancellationToken cancellationToken) =>
        (await FindObjectsAsync(userId, collection, [name], cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    private async Task<CalDavCalendar> CollectionAsync(FeedOwner owner, PrincipalContext principal, Calendar calendar, CalendarAcl acl, CalendarLevel level, CancellationToken cancellationToken)
    {
        var seq = await db.CalendarChanges.AsNoTracking().Where(c => c.CalendarId == calendar.Id).MaxAsync(c => (long?)c.Seq, cancellationToken).ConfigureAwait(false) ?? 0;
        var state = State(owner, principal, calendar, acl);
        var color = await db.CalendarPrefs.AsNoTracking().Where(p => p.UserId == owner.Id && p.CalendarId == calendar.Id).Select(p => p.Color)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var writable = calendar.FrozenAt is null && await CanWriteAsync(calendar, cancellationToken).ConfigureAwait(false);
        return new CalDavCalendar(
            calendar.Id.ToString(),
            calendar,
            calendar.Name,
            calendar.Description,
            color ?? calendar.Color,
            calendar.DefaultTimeZone,
            string.Create(CultureInfo.InvariantCulture, $"{seq}-{state}"),
            string.Create(CultureInfo.InvariantCulture, $"{TokenPrefix}{seq}:{clock.Now().ToUnixTimeSeconds()}:{state}"),
            writable && level >= CalendarLevel.Contribute,
            writable && level >= CalendarLevel.Edit);
    }

    private async Task<(CalDavCalendar Collection, IReadOnlyList<CalDavObject> Objects)> SharedCollectionAsync(FeedOwner owner, CancellationToken cancellationToken)
    {
        var objects = await RenderAsync(owner.Id, null, await ViewsAsync(owner.Id, null, null, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var ctag = Digest(string.Join('\n', objects.OrderBy(o => o.Name, StringComparer.Ordinal).Select(o => o.Name + o.ETag)));
        return (new CalDavCalendar(SharedId, null, FeedTexts.For(owner.Locale).SharedWithMe, null, Calendar.DefaultColor, owner.TimeZone, ctag, null, false, false), objects);
    }

    /// <summary>
    /// Everything besides the events themselves that decides what the user sees in the calendar: their groups and roles,
    /// the calendar's grants and settings, and the texts of the projection. Single events' overrides are not in here:
    /// their changes are in the sync log.
    /// </summary>
    private string State(FeedOwner owner, PrincipalContext principal, Calendar calendar, CalendarAcl acl)
    {
        var text = new StringBuilder()
            .Append(FeedRenderer.FormatVersion).Append('|').Append(owner.Id).Append('|').Append(owner.Locale).Append('|')
            .Append(brand.Value.ProductName).Append('|').Append(app.Value.PublicBaseUrl).Append('|')
            .Append(calendar.Id).Append('|').Append(acl.Owner).Append('|').Append(acl.RoleDefaults).Append('|')
            .Append(acl.CreatorsManageOwnEvents).Append('|').Append(acl.CreatorsMayShareExternally);
        foreach (var (group, role) in principal.Groups.OrderBy(g => g.Key))
        {
            text.Append('|').Append(group).Append(':').Append(role);
        }

        foreach (var grant in acl.Grants.Select(g => $"{g.Principal}={g.Level}").Order(StringComparer.Ordinal))
        {
            text.Append('|').Append(grant);
        }

        return Digest(text.ToString());
    }

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];

    private static (long Seq, Instant At, string State)? ParseToken(string token)
    {
        var parts = token.StartsWith(TokenPrefix, StringComparison.Ordinal) ? token[TokenPrefix.Length..].Split(':') : [];
        return parts.Length == 3
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seq)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var at)
            && at <= 253_402_300_799
                ? (seq, Instant.FromUnixTimeSeconds(at), parts[2])
                : null;
    }

    private async Task<IReadOnlyList<EventView>> ViewsAsync(Guid userId, Guid? calendarId, Instant? from, CancellationToken cancellationToken)
    {
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var start = from is { } f && f > _beginning ? f : _beginning;
        if (calendarId is { } id)
        {
            return await calendars.FindAclAsync(id, cancellationToken).ConfigureAwait(false) is { } calendar
                ? await queries.FeedAsync(principal, [calendar], false, [], start, MaxObjects, cancellationToken).ConfigureAwait(false)
                : [];
        }

        var visible = await calendars.VisibleAsync(principal, cancellationToken: cancellationToken).ConfigureAwait(false);
        return await queries.FeedAsync(principal, [], true, [.. visible.Select(v => v.Calendar.Id)], start, MaxObjects, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Events by id, only those that belong to the collection (null: shared with me).</summary>
    private async Task<IReadOnlyList<EventView>> VisibleAsync(Guid userId, Guid? calendarId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var principal = await calendars.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var (views, _) = await queries.ByIdsAsync(principal, ids, cancellationToken).ConfigureAwait(false);
        return [.. views.Where(v => calendarId is { } id ? v.Event.CalendarId == id : v.SharedWithMe)];
    }

    private async Task<Dictionary<string, Guid>> ResolveNamesAsync(Guid? calendarId, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (calendarId is { } id)
        {
            foreach (var chunk in names.Distinct(StringComparer.Ordinal).Chunk(1000))
            {
                foreach (var row in await db.CalDavResources.AsNoTracking().Where(r => r.CalendarId == id && chunk.Contains(r.Name)).ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    result[row.Name] = row.EventId;
                }
            }
        }

        foreach (var name in names)
        {
            if (!result.ContainsKey(name) && name.EndsWith(".ics", StringComparison.Ordinal) && Guid.TryParseExact(name[..^4], "D", out var eventId))
            {
                result[name] = eventId;
            }
        }

        return result;
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(Guid? calendarId, IReadOnlyCollection<Guid> eventIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        if (calendarId is { } id)
        {
            foreach (var chunk in eventIds.Chunk(1000))
            {
                foreach (var row in await db.CalDavResources.AsNoTracking().Where(r => r.CalendarId == id && chunk.Contains(r.EventId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    result[row.EventId] = row.Name;
                }
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<CalDavObject>> RenderAsync(Guid userId, Guid? calendarId, IReadOnlyList<EventView> views, CancellationToken cancellationToken)
    {
        if (views.Count == 0)
        {
            return [];
        }

        var owner = await OwnerAsync(userId, cancellationToken).ConfigureAwait(false);
        var names = await NamesAsync(calendarId, [.. views.Select(v => v.Event.Id)], cancellationToken).ConfigureAwait(false);
        var alarms = new Dictionary<Guid, string>();
        foreach (var chunk in views.Select(v => v.Event.Id).Chunk(1000))
        {
            foreach (var row in await db.EventAlarms.AsNoTracking().Where(a => a.UserId == userId && chunk.Contains(a.EventId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                alarms[row.EventId] = row.Alarms;
            }
        }

        var writable = new Dictionary<Guid, bool>();
        foreach (var calendar in views.Select(v => v.Calendar).DistinctBy(c => c.Id))
        {
            writable[calendar.Id] = calendar.FrozenAt is null && await CanWriteAsync(calendar, cancellationToken).ConfigureAwait(false);
        }

        var texts = FeedTexts.For(owner.Locale);
        var now = clock.Now();
        var baseUrl = new Uri(app.Value.PublicBaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        return [.. views.Select(view =>
        {
            var canEdit = view.Level >= EventLevel.Edit;
            var document = new FeedDocument(
                string.Empty,
                owner.TimeZone,
                texts,
                canEdit ? FeedLabelMode.None : FeedLabelMode.DescriptionOnly,
                NativeUids: calendarId is not null,
                AccessProperties: true,
                brand.Value.ProductName,
                baseUrl,
                now,
                [new FeedItem(view.Event, view.Level, ReadAlarms(alarms.GetValueOrDefault(view.Event.Id)))]);
            var text = FeedRenderer.RenderObject(document, out var content);
            return new CalDavObject(names.GetValueOrDefault(view.Event.Id) ?? DefaultName(view.Event.Id), view, text, $"\"{Digest(content)}\"", canEdit && writable[view.Calendar.Id]);
        })];
    }

    private static List<IcsComponent>? ReadAlarms(string? alarms) =>
        alarms is null ? null : IcsReader.Read($"BEGIN:VCALENDAR\r\n{alarms}END:VCALENDAR\r\n", 0, out _, out _)?[0].Components;

    /// <summary>plans.md: writing over CalDAV needs a paid plan (or self-hosting) of the calendar's owner; reading never does.</summary>
    private async Task<bool> CanWriteAsync(Calendar calendar, CancellationToken cancellationToken) =>
        (await entitlements.GetAsync(await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false)).Plan != Plan.Free;

    private async Task EnsurePlanAsync(Calendar calendar, CancellationToken cancellationToken)
    {
        if (!await CanWriteAsync(calendar, cancellationToken).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.FeatureNotInPlan, "Changing events from calendar apps needs the Pro plan.", new Dictionary<string, object?>(StringComparer.Ordinal) { ["feature"] = "caldav_write" });
        }
    }
}
