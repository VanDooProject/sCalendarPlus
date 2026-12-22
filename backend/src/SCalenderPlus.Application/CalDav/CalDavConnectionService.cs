using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Subscriptions;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.CalDav;

/// <summary>How many events of a link are synced, how many cannot be, and how many booking pages store their appointments there.</summary>
public sealed record CalDavLinkView(CalDavLink Link, int EventCount, int SkippedCount, int BookingPageCount);

public sealed record CalDavConnectionView(CalDavConnection Connection, IReadOnlyList<CalDavLinkView> Links);

/// <summary>
/// Connected accounts on external CalDAV servers and the calendars linked from them (ical-caldav.md §4): every user
/// manages only their own. <see cref="CalDavSyncService"/> does the syncing.
/// </summary>
public sealed class CalDavConnectionService(
    IAppDbContext db,
    CalDavClient client,
    ICredentialProtector protector,
    CalendarAccessLoader calendars,
    IEntitlementService entitlements,
    IJobScheduler jobs,
    IAuditLog audit,
    IOptions<AppOptions> app,
    IOptions<OutboundOptions> outbound,
    IClock clock)
{
    /// <summary>Accounts per user.</summary>
    public const int MaxPerUser = 10;

    /// <summary>Linked calendars per account.</summary>
    public const int MaxLinks = 50;

    private static readonly TimeSpan _timeLimit = TimeSpan.FromSeconds(30);

    public async Task<IReadOnlyList<CalDavConnectionView>> ListAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        var connections = await db.CalDavConnections.AsNoTracking().Include(c => c.Links).Where(c => c.UserId == actorId).OrderBy(c => c.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return await ViewsAsync(connections, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signs in to the server and stores the account when that works.</summary>
    /// <exception cref="AppException"><c>validation_failed</c>, <c>caldav_failed</c> (with <c>reason</c>), <c>conflict</c> for the same account again or beyond <see cref="MaxPerUser"/>.</exception>
    public async Task<CalDavConnectionView> CreateAsync(Guid actorId, string? name, string serverUrl, string username, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(username);
        var url = ParseUrl(serverUrl);
        var user = username.Trim();
        if (user.Length is 0 or > CalDavConnection.UsernameMaxLength || user.Contains(':', StringComparison.Ordinal))
        {
            throw Validation.Failed("username", $"Use 1 to {CalDavConnection.UsernameMaxLength} characters without a colon.");
        }

        CheckPassword(password);
        var label = CheckName(string.IsNullOrWhiteSpace(name) ? url.Host : name);
        await DiscoverAsync(new DavCredentials(user, password), url, cancellationToken).ConfigureAwait(false);
        return await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(actorId, ct).ConfigureAwait(false);
            var existing = await db.CalDavConnections.AsNoTracking().Where(c => c.UserId == actorId).ToListAsync(ct).ConfigureAwait(false);
            if (existing.Count >= MaxPerUser)
            {
                throw new AppException(ErrorCodes.Conflict, $"You have {MaxPerUser} connected accounts; disconnect one first.");
            }

            if (existing.Any(c => c.ServerUrl == url.AbsoluteUri && string.Equals(c.Username, user, StringComparison.OrdinalIgnoreCase)))
            {
                throw new AppException(ErrorCodes.Conflict, "This account is already connected.");
            }

            var now = clock.Now();
            var connection = new CalDavConnection
            {
                Id = Guid.CreateVersion7(),
                UserId = actorId,
                Name = label,
                ServerUrl = url.AbsoluteUri,
                Username = user,
                ProtectedPassword = protector.Protect(password),
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.CalDavConnections.Add(connection);
            audit.Record(CalDavAuditActions.Connected, CalDavAuditActions.ResourceType, connection.Id.ToString(), null, State(connection), actorId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new CalDavConnectionView(connection, []);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renames the account or replaces its password; a new password is tried first and resumes the sync.</summary>
    public async Task<CalDavConnectionView> UpdateAsync(Guid actorId, Guid id, string? name, string? password, CancellationToken cancellationToken = default)
    {
        var connection = await RequireAsync(actorId, id, cancellationToken).ConfigureAwait(false);
        var before = State(connection);
        var now = clock.Now();
        if (name is not null)
        {
            connection.Name = CheckName(name);
        }

        if (password is not null)
        {
            CheckPassword(password);
            await DiscoverAsync(new DavCredentials(connection.Username, password), new Uri(connection.ServerUrl), cancellationToken).ConfigureAwait(false);
            connection.ProtectedPassword = protector.Protect(password);
            connection.NeedsReconnect = false;
            foreach (var link in connection.Links)
            {
                link.ConsecutiveFailures = 0;
                link.LastError = null;
                link.NextRunAt = now;
            }

            audit.Record(CalDavAuditActions.PasswordChanged, CalDavAuditActions.ResourceType, id.ToString(), null, null, actorId);
        }

        connection.UpdatedAt = now;
        if (State(connection) != before)
        {
            audit.Record(CalDavAuditActions.Updated, CalDavAuditActions.ResourceType, id.ToString(), before, State(connection), actorId);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return (await ViewsAsync([connection], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Forgets the account and its password; all events stay where they are, on both sides.</summary>
    public async Task DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var connection = await RequireAsync(actorId, id, cancellationToken).ConfigureAwait(false);
        db.CalDavConnections.Remove(connection);
        audit.Record(CalDavAuditActions.Disconnected, CalDavAuditActions.ResourceType, id.ToString(), State(connection), null, actorId);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The calendars the account has now, asked from the server.</summary>
    public async Task<IReadOnlyList<RemoteCalendar>> RemoteCalendarsAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var connection = await RequireAsync(actorId, id, cancellationToken).ConfigureAwait(false);
        return await DiscoverAsync(Credentials(connection), new Uri(connection.ServerUrl), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Links one of the account's calendars with a calendar the user manages, or for live use without one.</summary>
    public async Task<CalDavLinkView> LinkAsync(Guid actorId, Guid id, string remoteUrl, CalDavLinkMode mode, Guid? calendarId, bool sendRestricted, CancellationToken cancellationToken = default)
    {
        if ((mode == CalDavLinkMode.LiveOnly) != (calendarId is null))
        {
            throw Validation.Failed("calendarId", "Name a calendar for a synced link and none for a live one.");
        }

        if (calendarId is { } local)
        {
            await RequireCalendarAsync(actorId, local, mode, cancellationToken).ConfigureAwait(false);
        }

        // The address must be one the server lists for this account: it decides where the password goes.
        var remote = (await RemoteCalendarsAsync(actorId, id, cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Url.AbsoluteUri == remoteUrl)
            ?? throw Validation.Failed("url", "This account has no such calendar.");
        if (remote.ReadOnly && mode != CalDavLinkMode.PullOnly)
        {
            throw Validation.Failed("mode", "This calendar is read-only on the other server; it can only be received.");
        }

        return await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(actorId, ct).ConfigureAwait(false);
            var connection = await RequireAsync(actorId, id, ct).ConfigureAwait(false);
            if (connection.Links.Count >= MaxLinks)
            {
                throw new AppException(ErrorCodes.Conflict, $"At most {MaxLinks} calendars of an account can be linked.");
            }

            if (connection.Links.Exists(l => l.Url == remoteUrl)
                || (calendarId is not null && await db.CalDavLinks.AnyAsync(l => l.CalendarId == calendarId, ct).ConfigureAwait(false)))
            {
                throw new AppException(ErrorCodes.Conflict, "One of the two calendars is already linked.");
            }

            var now = clock.Now();
            var link = new CalDavLink
            {
                Id = Guid.CreateVersion7(),
                ConnectionId = id,
                Url = remoteUrl,
                Name = remote.Name.Length <= CalDavLink.NameMaxLength ? remote.Name : remote.Name[..CalDavLink.NameMaxLength],
                Mode = mode,
                CalendarId = calendarId,
                SendRestricted = sendRestricted,
                NextRunAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.CalDavLinks.Add(link);
            audit.Record(CalDavAuditActions.Linked, CalDavAuditActions.ResourceType, id.ToString(), null, State(link), actorId);
            if (mode != CalDavLinkMode.LiveOnly)
            {
                await CalDavSyncService.EnqueueAsync(jobs, link.Id, ct: ct).ConfigureAwait(false);
            }

            await SaveAsync(ct).ConfigureAwait(false);
            return new CalDavLinkView(link, 0, 0, 0);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the direction of a synced link, or whether events with their own permissions are sent.</summary>
    public async Task<CalDavLinkView> UpdateLinkAsync(Guid actorId, Guid linkId, CalDavLinkMode? mode, bool? sendRestricted, CancellationToken cancellationToken = default)
    {
        var link = await RequireLinkAsync(actorId, linkId, cancellationToken).ConfigureAwait(false);
        var before = State(link);
        if (mode is { } wanted && wanted != link.Mode)
        {
            if (link.CalendarId is not { } calendarId || wanted == CalDavLinkMode.LiveOnly)
            {
                throw Validation.Failed("mode", "Remove the link and add it again to change between synced and live.");
            }

            await RequireCalendarAsync(actorId, calendarId, wanted, cancellationToken).ConfigureAwait(false);
            link.Mode = wanted;
        }

        link.SendRestricted = sendRestricted ?? link.SendRestricted;
        if (State(link) != before)
        {
            link.SentSeq = null; // compare everything again
            link.NextRunAt = link.UpdatedAt = clock.Now();
            audit.Record(CalDavAuditActions.LinkUpdated, CalDavAuditActions.ResourceType, link.ConnectionId.ToString(), before, State(link), actorId);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return (await LinkViewsAsync([link], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Ends the sync; all events stay where they are, on both sides.</summary>
    public async Task UnlinkAsync(Guid actorId, Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await RequireLinkAsync(actorId, linkId, cancellationToken).ConfigureAwait(false);
        db.CalDavLinks.Remove(link);
        audit.Record(CalDavAuditActions.Unlinked, CalDavAuditActions.ResourceType, link.ConnectionId.ToString(), State(link), null, actorId);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a sync now; <paramref name="confirmDeletions"/> lets it delete the events that disappeared remotely.</summary>
    public async Task SyncNowAsync(Guid actorId, Guid linkId, bool confirmDeletions, CancellationToken cancellationToken = default)
    {
        var link = await RequireLinkAsync(actorId, linkId, cancellationToken).ConfigureAwait(false);
        if (link.Mode == CalDavLinkMode.LiveOnly || link.Connection!.NeedsReconnect)
        {
            throw new AppException(ErrorCodes.Conflict, link.Mode == CalDavLinkMode.LiveOnly ? "Live calendars are not synced." : "Enter the account's new password first.");
        }

        await CalDavSyncService.EnqueueAsync(jobs, linkId, confirmDeletions, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RequireCalendarAsync(Guid actorId, Guid calendarId, CalDavLinkMode mode, CancellationToken cancellationToken)
    {
        var calendar = (await calendars.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false)).Calendar;
        if (calendar.FrozenAt is not null)
        {
            throw CalendarErrors.Frozen();
        }

        if (mode == CalDavLinkMode.TwoWay)
        {
            var subject = await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
            if ((await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Plan == Plan.Free)
            {
                throw new AppException(ErrorCodes.PlanLimitReached, "Two-way sync is not part of the Free plan; the calendar can only be received.");
            }
        }
    }

    private async Task<CalDavConnection> RequireAsync(Guid actorId, Guid id, CancellationToken cancellationToken) =>
        await db.CalDavConnections.Include(c => c.Links).SingleOrDefaultAsync(c => c.Id == id && c.UserId == actorId, cancellationToken).ConfigureAwait(false)
        ?? throw new AppException(ErrorCodes.NotFound, "Connected account not found.");

    private async Task<CalDavLink> RequireLinkAsync(Guid actorId, Guid linkId, CancellationToken cancellationToken) =>
        await db.CalDavLinks.Include(l => l.Connection).SingleOrDefaultAsync(l => l.Id == linkId && l.Connection!.UserId == actorId, cancellationToken).ConfigureAwait(false)
        ?? throw new AppException(ErrorCodes.NotFound, "Linked calendar not found.");

    private DavCredentials Credentials(CalDavConnection connection) =>
        new(connection.Username, protector.Unprotect(connection.ProtectedPassword) ?? throw Failed(CalDavErrors.AccessDenied));

    private async Task<IReadOnlyList<RemoteCalendar>> DiscoverAsync(DavCredentials credentials, Uri url, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        try
        {
            return await client.DiscoverAsync(credentials, url, limit.Token).ConfigureAwait(false);
        }
        catch (RemoteCalendarAccessDeniedException)
        {
            throw Failed(CalDavErrors.AccessDenied);
        }
        catch (RemoteCalendarUnreachableException ex)
        {
            throw Failed(ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Failed(CalDavErrors.Timeout);
        }
    }

    private static AppException Failed(string reason) => new(
        ErrorCodes.CalDavFailed,
        "The other server did not answer as a calendar server for this sign-in.",
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["reason"] = reason });

    private Uri ParseUrl(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (text.Length > CalDavConnection.UrlMaxLength || !Uri.TryCreate(text, UriKind.Absolute, out var url) || !DavUrl.IsAllowed(url, outbound.Value.AllowPrivateNetworks))
        {
            throw Validation.Failed("serverUrl", "Use the https:// address of a calendar server, without user name and password.");
        }

        var self = new Uri(app.Value.PublicBaseUrl);
        if (string.Equals(url.IdnHost, self.IdnHost, StringComparison.OrdinalIgnoreCase) && url.Port == self.Port)
        {
            throw Validation.Failed("serverUrl", "This is the address of this app. Share the calendar instead of connecting to it.");
        }

        return new Uri(url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped));
    }

    private static string CheckName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length is > 0 and <= CalDavConnection.NameMaxLength
            ? trimmed
            : throw Validation.Failed("name", $"Use 1 to {CalDavConnection.NameMaxLength} characters.");
    }

    private static void CheckPassword(string? password)
    {
        if (password is not { Length: > 0 and <= CalDavConnection.PasswordMaxLength })
        {
            throw Validation.Failed("password", $"Use 1 to {CalDavConnection.PasswordMaxLength} characters.");
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException(ErrorCodes.Conflict, "The calendar was synced or changed meanwhile. Try again.");
        }
    }

    private async Task<IReadOnlyList<CalDavConnectionView>> ViewsAsync(IReadOnlyList<CalDavConnection> connections, CancellationToken cancellationToken)
    {
        var links = (await LinkViewsAsync([.. connections.SelectMany(c => c.Links)], cancellationToken).ConfigureAwait(false)).ToLookup(l => l.Link.ConnectionId);
        return [.. connections.Select(c => new CalDavConnectionView(c, [.. links[c.Id].OrderBy(l => l.Link.Id)]))];
    }

    private async Task<IReadOnlyList<CalDavLinkView>> LinkViewsAsync(IReadOnlyList<CalDavLink> links, CancellationToken cancellationToken)
    {
        var ids = links.Select(l => l.Id).ToList();
        var counts = await db.CalDavLinkedEvents.Where(e => ids.Contains(e.LinkId)).GroupBy(e => e.LinkId)
            .Select(g => new { g.Key, Synced = g.Count(e => e.EventId != null && e.Skipped == null), Skipped = g.Count(e => e.Skipped != null) })
            .ToDictionaryAsync(g => g.Key, cancellationToken).ConfigureAwait(false);
        var pages = await db.BookingPages.Where(p => p.RemoteLinkId != null && ids.Contains(p.RemoteLinkId.Value)).GroupBy(p => p.RemoteLinkId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken).ConfigureAwait(false);
        return [.. links.Select(l => new CalDavLinkView(l, counts.GetValueOrDefault(l.Id)?.Synced ?? 0, counts.GetValueOrDefault(l.Id)?.Skipped ?? 0, pages.GetValueOrDefault(l.Id)))];
    }

    private static ConnectionState State(CalDavConnection c) => new(c.Name, new Uri(c.ServerUrl).Host);

    private static LinkState State(CalDavLink l) => new(l.Id, l.CalendarId, l.Mode, l.SendRestricted);

    private sealed record ConnectionState(string Name, string Host);

    private sealed record LinkState(Guid LinkId, Guid? CalendarId, CalDavLinkMode Mode, bool SendRestricted);
}

/// <summary>Audit actions of connected accounts; user name, password and remote addresses never appear, only the host.</summary>
public static class CalDavAuditActions
{
    public const string ResourceType = "caldav_connection";
    public const string Connected = "caldav_connection.created";
    public const string Updated = "caldav_connection.updated";
    public const string PasswordChanged = "caldav_connection.password_changed";
    public const string Disconnected = "caldav_connection.deleted";
    public const string Linked = "caldav_connection.calendar_linked";
    public const string LinkUpdated = "caldav_connection.link_updated";
    public const string Unlinked = "caldav_connection.calendar_unlinked";
}
