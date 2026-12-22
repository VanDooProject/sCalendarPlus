using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Events;

/// <summary>A changed event: as the reader sees it now, or null when it is gone for them (deleted, moved away, access lost).</summary>
public sealed record SyncedEventChange(Guid EventId, EventView? View);

/// <summary>Changes since a token; <see cref="NextToken"/> continues after them, right away when <see cref="HasMore"/>.</summary>
public sealed record EventChangeSet(IReadOnlyList<SyncedEventChange> Items, string NextToken, bool HasMore);

/// <summary>
/// Incremental sync (roadmap M8, api.md "Changes"): the events of the calendars a user sees, and those shared with
/// them, that changed since a token — read from the sync log <c>calendar_changes</c> and resolved by the permission
/// engine now, so each event is reported once in its current state. An event the user can no longer see is a delete,
/// but only if they could see it before: other people's hidden events are never mentioned.
/// <para>
/// The log has no rows for changes of calendar access (a grant changes every event at once). The token therefore
/// carries a fingerprint of the user's access — group roles, their level on each calendar, events shared with them —
/// and answers <c>410 sync_token_invalid</c> when it no longer matches: the client then loads everything again. So
/// do tokens older than <see cref="MaxTokenAge"/> and tokens from before a database restore.
/// </para>
/// </summary>
public sealed class EventChangeFeed(IAppDbContext db, CalendarAccessLoader calendars, EventQueryService queries, IClock clock)
{
    /// <summary>The sync log may be trimmed after this time (data-model.md).</summary>
    public static readonly Duration MaxTokenAge = Duration.FromDays(90);

    public const int DefaultLimit = 500;
    public const int MaxLimit = 1000;

    /// <param name="since">A token of an earlier answer; null: no changes, only the token to start from.</param>
    /// <param name="calendarIds">Only events in these calendars; must stay the same while a token is used.</param>
    /// <param name="limit">How many log rows to read at most.</param>
    public async Task<EventChangeSet> SinceAsync(Guid actorId, string? since, IReadOnlyCollection<Guid>? calendarIds, int limit = DefaultLimit, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > MaxLimit)
        {
            throw Validation.Failed("limit", $"Use a limit between 1 and {MaxLimit}.");
        }

        // Before anything else is read: what commits later is reported next time (possibly again, never lost).
        var horizon = await db.ChangeHorizonAsync(cancellationToken).ConfigureAwait(false);
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, calendarIds, cancellationToken).ConfigureAwait(false);
        var visibleIds = visible.Select(v => v.Calendar.Id).ToList();
        var shared = await queries.SharedEventIdsAsync(principal, visibleIds, calendarIds, cancellationToken).ConfigureAwait(false);
        var fingerprint = Fingerprint(principal, visible, shared, calendarIds);
        var now = clock.Now();
        var end = new SyncToken(horizon.DatabaseId, horizon.Xid, 0, now.ToUnixTimeSeconds(), fingerprint);
        if (since is null)
        {
            return new EventChangeSet([], end.Encode(), false);
        }

        if (!SyncToken.TryDecode(since, out var token))
        {
            throw Validation.Failed("since", "The token is invalid; use nextToken of an earlier answer.");
        }

        if (token.DatabaseId != horizon.DatabaseId
            || token.Xid > horizon.Xid
            || now - Instant.FromUnixTimeSeconds(token.IssuedAt) > MaxTokenAge
            || !token.Access.AsSpan().SequenceEqual(fingerprint))
        {
            throw EventErrors.SyncTokenInvalid();
        }

        var (xid, seq, upTo) = (token.Xid, token.Seq, horizon.Xid);
        var rows = await db.CalendarChanges.AsNoTracking()
            .Where(c => c.Xid >= xid && (c.Xid > xid || c.Seq > seq) && c.Xid < upTo
                && (visibleIds.Contains(c.CalendarId) || shared.Contains(c.EventId)))
            .OrderBy(c => c.Xid).ThenBy(c => c.Seq)
            .Take(limit + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var hasMore = rows.Count > limit;
        if (hasMore)
        {
            rows.RemoveAt(limit);
            end = end with { Xid = rows[^1].Xid, Seq = rows[^1].Seq };
        }

        return new EventChangeSet(await ResolveAsync(principal, visible, rows, calendarIds, cancellationToken).ConfigureAwait(false), end.Encode(), hasMore);
    }

    private async Task<IReadOnlyList<SyncedEventChange>> ResolveAsync(
        PrincipalContext principal,
        IReadOnlyList<(Core.Calendars.Calendar Calendar, CalendarAcl Acl, CalendarLevel Level)> visible,
        List<CalendarChange> rows,
        IReadOnlyCollection<Guid>? calendarIds,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var byEvent = rows.GroupBy(r => r.EventId).ToList(); // in log order, so are the rows of each group
        var views = await queries.ViewsByIdAsync(principal, [.. byEvent.Select(g => g.Key)], calendarIds, cancellationToken).ConfigureAwait(false);
        var gone = byEvent.Where(g => !views.ContainsKey(g.Key)).ToList();
        var access = gone.Count == 0
            ? new Dictionary<Guid, (Guid? CreatorUserId, IReadOnlyList<EventOverride> Overrides)>()
            : await queries.AccessByIdAsync([.. gone.Select(g => g.Key)], cancellationToken).ConfigureAwait(false);
        var acls = visible.ToDictionary(v => v.Calendar.Id, v => v.Acl);

        var changes = new List<SyncedEventChange>(byEvent.Count);
        foreach (var group in byEvent)
        {
            if (views.TryGetValue(group.Key, out var view))
            {
                changes.Add(new SyncedEventChange(group.Key, view));
            }
            else if (WasVisible(group))
            {
                changes.Add(new SyncedEventChange(group.Key, null));
            }
        }

        return changes;

        // Could the reader see the event at any time in the range? Not only just before it: a token may be older than
        // the state the client loaded, since the log is read only up to the oldest running transaction. The calendar
        // access is the token's (the fingerprint matches). A transparent event counts as visible for free_busy viewers:
        // it may have been opaque before, and the log doesn't say.
        bool WasVisible(IGrouping<Guid, CalendarChange> range)
        {
            if (!access.TryGetValue(range.Key, out var current))
            {
                return true; // purged since
            }

            var sets = range.Where(r => r.OverridesBefore is not null).Select(r => LoggedOverrides.Parse(r.OverridesBefore!)).Append(current.Overrides).ToList();
            return range.Select(r => r.CalendarId).Distinct().Any(calendarId =>
                !acls.TryGetValue(calendarId, out var acl) // shared with the reader by name: that is why the row was read
                || sets.Any(set => PermissionEngine.ResolveLevel(principal, acl, new EventAcl(range.Key, calendarId, current.CreatorUserId, set)) != EventLevel.None));
        }
    }

    /// <summary>Everything besides an event's own overrides that decides which events the user sees, and how.</summary>
    private static byte[] Fingerprint(
        PrincipalContext principal,
        IReadOnlyList<(Core.Calendars.Calendar Calendar, CalendarAcl Acl, CalendarLevel Level)> visible,
        IReadOnlyList<Guid> shared,
        IReadOnlyCollection<Guid>? calendarIds)
    {
        var text = new StringBuilder();
        text.Append("user ").Append(principal.UserId).Append('\n');
        foreach (var (group, role) in principal.Groups.OrderBy(g => g.Key))
        {
            text.Append("group ").Append(group).Append(' ').Append((int)role).Append('\n');
        }

        foreach (var (calendar, acl, level) in visible.OrderBy(v => v.Calendar.Id))
        {
            text.Append("calendar ").Append(calendar.Id).Append(' ').Append((int)level).Append(acl.CreatorsManageOwnEvents ? " c" : string.Empty).Append('\n');
        }

        text.Append("shared ").AppendJoin(' ', shared).Append('\n');
        if (calendarIds is not null)
        {
            text.Append("only ").AppendJoin(' ', calendarIds.Distinct().Order());
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))[..SyncToken.AccessLength];
    }

    /// <summary>
    /// A position in the sync log, opaque to clients: everything up to (<see cref="Xid"/>, <see cref="Seq"/>) was
    /// read. Not signed: whatever a client puts in, the answer holds only what the client may see.
    /// </summary>
    private sealed record SyncToken(uint DatabaseId, ulong Xid, long Seq, long IssuedAt, byte[] Access)
    {
        public const int AccessLength = 16;
        private const byte Version = 1;
        private const int Length = 1 + 4 + 8 + 8 + 8 + AccessLength;

        public string Encode()
        {
            var bytes = new byte[Length];
            bytes[0] = Version;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), DatabaseId);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(5), Xid);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(13), Seq);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(21), IssuedAt);
            Access.CopyTo(bytes.AsSpan(29));
            return Base64Url.EncodeToString(bytes);
        }

        public static bool TryDecode(string value, out SyncToken token)
        {
            token = null!;
            if (value.Length != Base64Url.GetEncodedLength(Length) || !Base64Url.IsValid(value))
            {
                return false;
            }

            var bytes = Base64Url.DecodeFromChars(value);
            if (bytes[0] != Version || BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(21)) is var issued && issued is < 0 or > 253_402_300_799)
            {
                return false;
            }

            token = new SyncToken(
                BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1)),
                BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(5)),
                BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(13)),
                issued,
                bytes[29..]);
            return true;
        }
    }
}
