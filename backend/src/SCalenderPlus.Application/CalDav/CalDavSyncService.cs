using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Feeds;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.CalDav;

/// <summary>Scheduling of synced remote calendars (<c>CalDavClient__*</c>).</summary>
public sealed class CalDavClientOptions
{
    public const string SectionName = "CalDavClient";

    /// <summary>How often a remote calendar is checked for changes.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often the worker looks for due calendars and local changes to send.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(20);
}

/// <param name="ConfirmDeletions">The user confirmed that the events that disappeared remotely are to be deleted here.</param>
public sealed record CalDavSyncJob(Guid LinkId, bool ConfirmDeletions = false)
{
    public const string Type = "caldav.sync";

    public static string DedupeKey(Guid linkId) => $"{Type}:{linkId}";
}

internal sealed class CalDavSyncJobHandler(CalDavSyncService sync) : JobHandler<CalDavSyncJob>
{
    public override string Type => CalDavSyncJob.Type;

    protected override Task HandleAsync(CalDavSyncJob payload, JobContext context, CancellationToken cancellationToken) =>
        sync.RunAsync(payload.LinkId, payload.ConfirmDeletions, cancellationToken);
}

/// <summary>
/// The sync of one linked remote calendar (ical-caldav.md §4). Each run first takes over what changed remotely, then
/// sends what changed here. Both sides are compared as our own rendering of the event (<see cref="IcsMerge.Fingerprint"/>)
/// with <see cref="CalDavLinkedEvent.Base"/>, their last common state, so neither an echo of our own change nor a
/// server that rewrites events causes writes. It acts as the user who connected the account, item by item: every item
/// is saved on its own and a run that breaks off continues with the next.
/// </summary>
public sealed class CalDavSyncService(
    IAppDbContext db,
    CalDavClient client,
    ICredentialProtector protector,
    CalendarAccessLoader calendars,
    EventQueryService queries,
    EventService events,
    EventIcsService ics,
    IEntitlementService entitlements,
    IJobScheduler jobs,
    Microsoft.Extensions.Options.IOptions<AppOptions> app,
    Microsoft.Extensions.Options.IOptions<CalDavClientOptions> options,
    IClock clock)
{
    /// <summary>Most events of a remote calendar.</summary>
    public const int MaxEvents = 10_000;

    /// <summary>Most writes to the server in one run; the rest follows a minute later.</summary>
    public const int MaxWrites = 200;

    /// <summary>Events that may disappear remotely in one run without a confirmation; beyond that also half of all.</summary>
    public const int UnconfirmedDeletions = 10;

    /// <summary>Refused sign-ins in a row after which the account waits for a new password.</summary>
    private const int DenialsToStop = 3;

    private const int DueBatch = 200;

    private static readonly Guid _scheduleLock = new("b1f1d6b4-3a57-4b0f-8a42-52d0a1d6c7e2");
    private static readonly Duration _maxBackoff = Duration.FromDays(1);
    private static readonly Duration _relistAfter = Duration.FromHours(6);
    private static readonly Duration _minPause = Duration.FromSeconds(30);

    /// <summary>Sequence numbers of concurrent transactions do not commit in order: look back this far.</summary>
    private static readonly Duration _changeOverlap = Duration.FromMinutes(2);

    /// <summary>Queues a job for every link that is due or whose calendar changed here (safe on several workers).</summary>
    public Task<int> EnqueueDueAsync(CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(_scheduleLock, ct).ConfigureAwait(false);
            var now = clock.Now();
            var rested = now - _minPause;
            var due = await db.CalDavLinks
                .Where(l => l.Mode != CalDavLinkMode.LiveOnly && !l.Connection!.NeedsReconnect
                    && (l.NextRunAt <= now
                        || (l.Mode == CalDavLinkMode.TwoWay && l.ConsecutiveFailures == 0 && l.LastRunAt <= rested
                            && db.CalendarChanges.Any(c => c.CalendarId == l.CalendarId && c.Seq > l.SentSeq))))
                .OrderBy(l => l.NextRunAt).Take(DueBatch)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var link in due)
            {
                link.NextRunAt = now + Interval; // the run sets the real next time
                await EnqueueAsync(jobs, link.Id, ct: ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return due.Count;
        }, cancellationToken);

    internal static Task<bool> EnqueueAsync(IJobScheduler jobs, Guid linkId, bool confirmDeletions = false, CancellationToken ct = default) =>
        jobs.EnqueueUniqueAsync(
            CalDavSyncJob.Type,
            new CalDavSyncJob(linkId, confirmDeletions),
            CalDavSyncJob.DedupeKey(linkId) + (confirmDeletions ? ":confirmed" : string.Empty),
            new EnqueueOptions(MaxAttempts: 3),
            ct);

    public async Task RunAsync(Guid linkId, bool confirmDeletions = false, CancellationToken cancellationToken = default)
    {
        var link = await db.CalDavLinks.AsNoTracking().Include(l => l.Connection).SingleOrDefaultAsync(l => l.Id == linkId, cancellationToken).ConfigureAwait(false);
        if (link is not { CalendarId: { } calendarId } || link.Connection!.NeedsReconnect)
        {
            return; // removed, live only, or waiting for a new password
        }

        var run = new Run(link, calendarId) { ConfirmDeletions = confirmDeletions, StartedAt = clock.Now() };
        string? error;
        try
        {
            error = await PrepareAsync(run, cancellationToken).ConfigureAwait(false) ?? await SyncAsync(run, cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteCalendarUnreachableException ex)
        {
            error = ex.Message;
        }
        catch (RemoteCalendarAccessDeniedException ex)
        {
            error = ex.Message;
        }

        await FinishAsync(run, error, cancellationToken).ConfigureAwait(false);
    }

    private Duration Interval => Duration.FromTimeSpan(options.Value.Interval);

    /// <summary>Everything a run knows; the rows are detached copies, keyed by the remote path.</summary>
    private sealed class Run(CalDavLink link, Guid calendarId)
    {
        public CalDavLink Link { get; } = link;

        public Guid UserId { get; } = link.Connection!.UserId;

        public Guid CalendarId { get; } = calendarId;

        public Uri Url { get; } = new(link.Url);

        public bool ConfirmDeletions { get; init; }

        public Instant StartedAt { get; init; }

        public DavCredentials Credentials { get; set; } = null!;

        public DateTimeZone Zone { get; set; } = null!;

        public bool Sends { get; set; }

        public bool PlanReadOnly { get; set; }

        public Dictionary<string, CalDavLinkedEvent> Rows { get; set; } = null!;

        /// <summary>Events to compare with the server although the log does not name them: changed on both sides, or gone there but changed here.</summary>
        public HashSet<Guid> Conflicts { get; } = [];

        /// <summary>Events this run wrote here: their log entries are no local changes.</summary>
        public HashSet<Guid> Received { get; } = [];

        public string? CTag { get; set; }

        public bool Listed { get; set; }

        public int Writes { get; set; }

        /// <summary>Something is left: the next run compares everything again.</summary>
        public bool Incomplete { get; set; }

        /// <summary>What is left can be done right away.</summary>
        public bool Soon { get; set; }

        public long? SentSeq { get; set; }

        public int PendingDeletions { get; set; }
    }

    /// <returns>Why the run cannot start, or null.</returns>
    private async Task<string?> PrepareAsync(Run run, CancellationToken cancellationToken)
    {
        Calendars.CalendarAccess access;
        try
        {
            access = await calendars.RequireAsync(run.UserId, run.CalendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (AppException)
        {
            return CalDavErrors.LostAccess;
        }

        if (access.Calendar.FrozenAt is not null)
        {
            return CalDavErrors.CalendarFrozen;
        }

        if (protector.Unprotect(run.Link.Connection!.ProtectedPassword) is not { } password)
        {
            return CalDavErrors.AccessDenied;
        }

        run.Credentials = new DavCredentials(run.Link.Connection.Username, password);
        run.Zone = DateTimeZoneProviders.Tzdb.GetZoneOrNull(access.Calendar.DefaultTimeZone) ?? DateTimeZone.Utc;
        var subject = await CalendarAudit.PlanSubjectAsync(db, access.Calendar, cancellationToken).ConfigureAwait(false);
        var paid = (await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Plan != Plan.Free;
        run.Sends = run.Link.Mode == CalDavLinkMode.TwoWay && paid;
        run.PlanReadOnly = run.Link.Mode == CalDavLinkMode.TwoWay && !paid;
        run.Rows = await db.CalDavLinkedEvents.AsNoTracking().Where(e => e.LinkId == run.Link.Id).ToDictionaryAsync(e => e.Href, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <returns>A problem that the user must know although the run went through, or null.</returns>
    private async Task<string?> SyncAsync(Run run, CancellationToken cancellationToken)
    {
        var before = await db.CalendarChanges.Where(c => c.CalendarId == run.CalendarId).MaxAsync(c => (long?)c.Seq, cancellationToken).ConfigureAwait(false) ?? 0;
        run.CTag = await client.CTagAsync(run.Credentials, run.Url, cancellationToken).ConfigureAwait(false);
        if (run.CTag is null || run.CTag != run.Link.CTag || run.ConfirmDeletions || run.Link.LastListedAt is not { } listed || listed < run.StartedAt - _relistAfter)
        {
            await ReceiveAsync(run, cancellationToken).ConfigureAwait(false);
            run.Listed = true;
        }

        if (run.Sends)
        {
            await SendAsync(run, cancellationToken).ConfigureAwait(false);
        }

        if (!run.Incomplete && run.Sends)
        {
            // Entries of our own writes need no further run; anything else that came in meanwhile does.
            var since = await db.CalendarChanges.AsNoTracking().Where(c => c.CalendarId == run.CalendarId && c.Seq > before).OrderBy(c => c.Seq)
                .Select(c => new { c.Seq, c.EventId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            run.SentSeq = since.TakeWhile(c => run.Received.Contains(c.EventId)).Select(c => (long?)c.Seq).LastOrDefault() ?? before;
        }

        return run.PendingDeletions > 0 ? CalDavErrors.ManyDeletions : run.PlanReadOnly ? CalDavErrors.PlanReadOnly : null;
    }

    // ---- Remote changes -------------------------------------------------------------------------------------------

    private async Task ReceiveAsync(Run run, CancellationToken cancellationToken)
    {
        var listed = await client.ListAsync(run.Credentials, run.Url, cancellationToken).ConfigureAwait(false);
        if (listed.Count > MaxEvents)
        {
            throw new RemoteCalendarUnreachableException(CalDavErrors.TooLarge);
        }

        var etags = listed.Where(i => i.Href.Length <= CalDavLinkedEvent.HrefMaxLength).ToDictionary(i => i.Href, i => i.ETag, StringComparer.Ordinal);
        var changed = etags.Where(i => !run.Rows.TryGetValue(i.Key, out var row) || row.ETag is null || row.ETag != i.Value).Select(i => i.Key).ToList();
        foreach (var batch in changed.Chunk(CalDavClient.BatchSize))
        {
            foreach (var item in await client.ReadAsync(run.Credentials, run.Url, batch, cancellationToken).ConfigureAwait(false))
            {
                // The listed version, not the one of the answer: some servers count them differently.
                await AttemptAsync(run, () => ReceiveAsync(run, item.Href, etags.GetValueOrDefault(item.Href), item.Text!, cancellationToken)).ConfigureAwait(false);
            }
        }

        // Events that the server refused were never there.
        var gone = run.Rows.Values.Where(r => !etags.ContainsKey(r.Href) && !(r.SentFromHere && r.Skipped is not null)).ToList();
        var synced = gone.Count(r => r.EventId is not null);
        if (synced > Math.Max(UnconfirmedDeletions, run.Rows.Values.Count(r => r.EventId is not null) / 2) && !run.ConfirmDeletions)
        {
            run.PendingDeletions = synced;
            return;
        }

        foreach (var row in gone)
        {
            await AttemptAsync(run, () => RemovedRemotelyAsync(run, row, cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>Takes over one remote event that is new or has a new version.</summary>
    private async Task ReceiveAsync(Run run, string href, string? etag, string text, CancellationToken cancellationToken)
    {
        etag = etag is { Length: <= CalDavLinkedEvent.ETagMaxLength } ? etag : null;
        var row = run.Rows.GetValueOrDefault(href);
        EventObject source;
        try
        {
            source = ics.Read(text, run.Zone, run.CalendarId, run.UserId) with { Alarms = null };
        }
        catch (AppException)
        {
            // Not representable here (an unsupported rule, a task): the local copy, if any, stays as it was.
            await SaveAsync(run, row ?? NewRow(run, href), r => (r.ETag, r.Skipped) = (etag, "unsupported"), cancellationToken).ConfigureAwait(false);
            return;
        }

        var remote = Render(source.Event);
        var local = row?.EventId is { } id ? await FindAsync(run, id, cancellationToken).ConfigureAwait(false) : null;
        if (row is { Base: { } common } && row.EventId is not null)
        {
            if (Same(remote, common))
            {
                await SaveAsync(run, row, r => (r.ETag, r.Skipped) = (etag, null), cancellationToken).ConfigureAwait(false);
                return; // only the version or parts we do not store changed
            }

            if (local is not null && run.Sends && !Same(Render(local.Event), common))
            {
                run.Conflicts.Add(local.Event.Id); // changed on both sides: merged when sending
                await SaveAsync(run, row, r => r.ETag = etag, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        if (local is null && await queries.IdByUidAsync(run.CalendarId, source.Event.Uid, cancellationToken).ConfigureAwait(false) is { } sameUid)
        {
            // Linked before, or imported from the same calendar: join them, the remote version counts.
            if (run.Rows.Values.Any(r => r.EventId == sameUid))
            {
                await SaveAsync(run, row ?? NewRow(run, href), r => (r.ETag, r.Skipped) = (etag, "duplicate"), cancellationToken).ConfigureAwait(false);
                return;
            }

            local = await FindAsync(run, sameUid, cancellationToken).ConfigureAwait(false);
        }

        if (local is { Level: < EventLevel.Edit } || (local is null && await HiddenAsync(run, row, source.Event.Uid, cancellationToken).ConfigureAwait(false)))
        {
            // Its own permissions keep the user who connected the account out.
            await SaveAsync(run, row ?? NewRow(run, href), r => (r.ETag, r.Skipped) = (etag, "no_access"), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (local is null)
        {
            // New, or deleted here but changed there meanwhile: the change wins.
            await ics.CreateAsync(run.UserId, source, ev => Stage(run, row ?? NewRow(run, href), r => (r.EventId, r.ETag, r.Base, r.Skipped) = (ev.Id, etag, remote, null)), cancellationToken).ConfigureAwait(false);
            run.Received.Add(source.Event.Id);
            return;
        }

        run.Received.Add(local.Event.Id);
        Stage(run, row ?? NewRow(run, href), r => (r.EventId, r.ETag, r.Base, r.Skipped) = (local.Event.Id, etag, remote, null));
        await ics.ReplaceAsync(run.UserId, local.Event.Id, source, keepAlarms: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); // the row, if the event was equal
    }

    private async Task RemovedRemotelyAsync(Run run, CalDavLinkedEvent row, CancellationToken cancellationToken)
    {
        if (row.EventId is { } id && await FindAsync(run, id, cancellationToken).ConfigureAwait(false) is { } local)
        {
            if (run.Sends && row.Base is { } common && !Same(Render(local.Event), common))
            {
                run.Conflicts.Add(id); // changed here meanwhile: the change wins, the event is sent again
            }
            else
            {
                run.Received.Add(id);
                Forget(run, row);
                await events.DeleteAsync(run.UserId, id, cancellationToken: cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        Forget(run, row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- Local changes --------------------------------------------------------------------------------------------

    private async Task SendAsync(Run run, CancellationToken cancellationToken)
    {
        List<Guid> candidates;
        if (run.Link.SentSeq is { } sent)
        {
            var overlap = (run.Link.LastRunAt ?? run.StartedAt) - _changeOverlap;
            candidates = await db.CalendarChanges.Where(c => c.CalendarId == run.CalendarId && (c.Seq > sent || c.At >= overlap))
                .Select(c => c.EventId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            candidates = [.. await queries.LiveIdsAsync(run.CalendarId, cancellationToken).ConfigureAwait(false), .. run.Rows.Values.Select(r => r.EventId).OfType<Guid>()];
        }

        var principal = await calendars.PrincipalAsync(run.UserId, cancellationToken).ConfigureAwait(false);
        foreach (var batch in candidates.Concat(run.Conflicts).Distinct().Chunk(200))
        {
            var (views, _) = await queries.ByIdsAsync(principal, batch, cancellationToken).ConfigureAwait(false);
            var here = views.Where(v => v.Event.CalendarId == run.CalendarId).ToDictionary(v => v.Event.Id);
            var rows = run.Rows.Values.Where(r => r.EventId is not null).ToDictionary(r => r.EventId!.Value);
            foreach (var id in batch)
            {
                if (run.Writes >= MaxWrites)
                {
                    run.Incomplete = run.Soon = true;
                    return;
                }

                var row = rows.GetValueOrDefault(id);
                if (here.GetValueOrDefault(id) is { } view)
                {
                    await AttemptAsync(run, () => SendAsync(run, view, row, cancellationToken)).ConfigureAwait(false);
                }
                else if (row is not null)
                {
                    await AttemptAsync(run, () => RemovedHereAsync(run, row, cancellationToken)).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task SendAsync(Run run, EventView view, CalDavLinkedEvent? row, CancellationToken cancellationToken)
    {
        var hidden = view.Level < EventLevel.Read;
        var restricted = hidden || (view.Event.HasOverrides && !run.Link.SendRestricted);
        if (row is null)
        {
            if (!restricted)
            {
                await SendNewAsync(run, view.Event, null, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (restricted && row.SentFromHere)
        {
            await TakeBackAsync(run, row, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (hidden)
        {
            return;
        }

        var local = Render(view.Event, out var document);
        if (row.Base is { } same && Same(local, same))
        {
            return;
        }

        var fresh = row is { SentFromHere: true, Skipped: not null } ? null : await client.GetAsync(run.Credentials, run.Url, row.Href, cancellationToken).ConfigureAwait(false);
        if (fresh is null || row.Base is not { } common)
        {
            await SendNewAsync(run, view.Event, row, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (IcsMerge.Apply(fresh.Text!, common, document, clock.Now()) is not { } merged)
        {
            await SaveAsync(run, row, r => r.Skipped = "unsupported", cancellationToken).ConfigureAwait(false);
            return;
        }

        run.Writes++;
        var result = await client.PutAsync(run.Credentials, run.Url, row.Href, merged, fresh.ETag ?? "*", cancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case PutOutcome.Conflict:
                run.Incomplete = run.Soon = true; // changed at this very moment: the next run sees both changes
                return;
            case PutOutcome.Refused:
                await SaveAsync(run, row, r => r.Skipped = "refused", cancellationToken).ConfigureAwait(false);
                return;
        }

        // What the server changed meanwhile is in the merged event: take that over here.
        var source = ics.Read(merged, run.Zone, run.CalendarId, run.UserId) with { Alarms = null };
        run.Received.Add(view.Event.Id);
        Stage(run, row, r => (r.ETag, r.Base, r.Skipped) = (null, Render(source.Event), null));
        await ics.ReplaceAsync(run.UserId, view.Event.Id, source, current => Unchanged(view, current), keepAlarms: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes an event from the server that got permissions of its own after it was sent.</summary>
    private async Task TakeBackAsync(Run run, CalDavLinkedEvent row, CancellationToken cancellationToken)
    {
        if (row.Skipped != "refused")
        {
            run.Writes++;
            await client.DeleteAsync(run.Credentials, run.Url, row.Href, ifMatch: null, cancellationToken).ConfigureAwait(false);
        }

        Forget(run, row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SendNewAsync(Run run, Event ev, CalDavLinkedEvent? row, CancellationToken cancellationToken)
    {
        var content = Render(ev, out var document);
        var href = row?.Href ?? RemoteCalendars.HrefFor(run.Url, ev.Uid);
        if (row is null && run.Rows.TryGetValue(href, out var other) && other.EventId is not null)
        {
            run.Incomplete = run.Soon = true; // the address still belongs to a deleted event that is about to be removed
            return;
        }

        run.Writes++;
        var result = await client.PutAsync(run.Credentials, run.Url, href, document, ifMatch: null, cancellationToken).ConfigureAwait(false);

        run.Received.Add(ev.Id);
        await SaveAsync(
            run,
            row ?? run.Rows.GetValueOrDefault(href) ?? NewRow(run, href),
            r =>
            {
                // A conflict is an earlier attempt that arrived without us knowing; the next listing compares it.
                (r.EventId, r.ETag, r.Base) = (ev.Id, null, content);
                r.SentFromHere = true;
                r.Skipped = result.Outcome == PutOutcome.Refused ? "refused" : null;
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RemovedHereAsync(Run run, CalDavLinkedEvent row, CancellationToken cancellationToken)
    {
        if (await queries.IsLiveInAsync(row.EventId!.Value, run.CalendarId, cancellationToken).ConfigureAwait(false))
        {
            // Not deleted, only hidden from the user who connected the account.
            if (row.SentFromHere)
            {
                await TakeBackAsync(run, row, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (row.SentFromHere && row.Skipped is not null)
        {
            Forget(run, row);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (row.Skipped is not null)
        {
            return; // it cannot be read, or the server does not let us delete it
        }

        run.Writes++;
        if (await client.GetAsync(run.Credentials, run.Url, row.Href, cancellationToken).ConfigureAwait(false) is { } fresh)
        {
            if (row.Base is { } common && !Same(Render(ics.Read(fresh.Text!, run.Zone, run.CalendarId, run.UserId).Event), common))
            {
                await ReceiveAsync(run, row.Href, null, fresh.Text!, cancellationToken).ConfigureAwait(false); // changed there meanwhile: the change wins
                return;
            }

            if (!await client.DeleteAsync(run.Credentials, run.Url, row.Href, fresh.ETag, cancellationToken).ConfigureAwait(false))
            {
                await SaveAsync(run, row, r => r.Skipped = "refused", cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        Forget(run, row);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------

    /// <summary>Runs the work on one event. A race with a user (or a UID taken meanwhile) leaves it to the next run.</summary>
    private async Task AttemptAsync(Run run, Func<Task> action)
    {
        db.StopTracking();
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (AppException)
        {
            run.Incomplete = true;
        }
        finally
        {
            db.StopTracking();
        }
    }

    private static void Unchanged(EventView expected, EventView current)
    {
        if (current.Event.Version != expected.Event.Version)
        {
            throw EventErrors.Changed();
        }
    }

    private async Task<EventView?> FindAsync(Run run, Guid eventId, CancellationToken cancellationToken)
    {
        var principal = await calendars.PrincipalAsync(run.UserId, cancellationToken).ConfigureAwait(false);
        var (views, _) = await queries.ByIdsAsync(principal, [eventId], cancellationToken).ConfigureAwait(false);
        return views.SingleOrDefault(v => v.Event.CalendarId == run.CalendarId);
    }

    private async Task<bool> HiddenAsync(Run run, CalDavLinkedEvent? row, string uid, CancellationToken cancellationToken) =>
        (row?.EventId is { } id && await queries.IsLiveInAsync(id, run.CalendarId, cancellationToken).ConfigureAwait(false))
        || await queries.UidTakenAsync(run.CalendarId, uid, cancellationToken).ConfigureAwait(false);

    private static bool Same(string left, string right) => IcsMerge.Fingerprint(left) == IcsMerge.Fingerprint(right);

    private string Render(Event ev) => Render(ev, out _);

    /// <summary>The event as a calendar object for the other server: everything we store, without links to this app.</summary>
    private string Render(Event ev, out string document)
    {
        document = FeedRenderer.RenderObject(
            new FeedDocument(
                string.Empty,
                ev.TimeZone ?? "UTC",
                FeedTexts.For(null),
                FeedLabelMode.None,
                NativeUids: true,
                AccessProperties: false,
                ProductName: string.Empty, // only in the footer of access properties
                new Uri(app.Value.PublicBaseUrl.TrimEnd('/') + "/", UriKind.Absolute),
                clock.Now(),
                [new FeedItem(ev, EventLevel.Manage)]),
            out _);
        return document;
    }

    private static CalDavLinkedEvent NewRow(Run run, string href) => new() { LinkId = run.Link.Id, Href = href };

    /// <summary>Stages a row for the next save, together with the event it belongs to.</summary>
    private void Stage(Run run, CalDavLinkedEvent row, Action<CalDavLinkedEvent> change)
    {
        change(row);
        if (row.Id == Guid.Empty)
        {
            row.Id = Guid.CreateVersion7();
            db.CalDavLinkedEvents.Add(row);
        }
        else
        {
            db.CalDavLinkedEvents.Update(row);
        }

        run.Rows[row.Href] = row;
    }

    private async Task SaveAsync(Run run, CalDavLinkedEvent row, Action<CalDavLinkedEvent> change, CancellationToken cancellationToken)
    {
        Stage(run, row, change);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Forget(Run run, CalDavLinkedEvent row)
    {
        db.CalDavLinkedEvents.Remove(row);
        run.Rows.Remove(row.Href);
    }

    private async Task FinishAsync(Run run, string? error, CancellationToken cancellationToken)
    {
        db.StopTracking();
        var link = await db.CalDavLinks.Include(l => l.Connection).SingleOrDefaultAsync(l => l.Id == run.Link.Id, cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return;
        }

        var now = clock.Now();
        var failed = error is not (null or CalDavErrors.ManyDeletions or CalDavErrors.PlanReadOnly);
        link.LastRunAt = now;
        link.LastError = error;
        link.PendingDeletions = run.PendingDeletions;
        if (failed)
        {
            link.ConsecutiveFailures++;
            var backoff = Interval * Math.Pow(2, Math.Min(link.ConsecutiveFailures - 1, 10));
            link.NextRunAt = now + Duration.Min(backoff, _maxBackoff);
            if (error == CalDavErrors.AccessDenied && link.ConsecutiveFailures >= DenialsToStop)
            {
                link.Connection!.NeedsReconnect = true;
            }
        }
        else
        {
            link.ConsecutiveFailures = 0;
            link.LastSuccessAt = now;
            link.NextRunAt = now + (run.Soon ? Duration.FromMinutes(1) : Interval);
            if (run.Incomplete)
            {
                link.CTag = null;
            }
            else if (run.Listed)
            {
                link.LastListedAt = now;
                link.CTag = run.PendingDeletions == 0 && run.CTag is { Length: <= CalDavLink.CTagMaxLength } ? run.CTag : null;
            }

            link.SentSeq = run.SentSeq; // null compares all events in the next run
            if (link.UpdatedAt != run.Link.UpdatedAt)
            {
                // The user changed the settings meanwhile: they need a run of their own.
                link.SentSeq = null;
                link.NextRunAt = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
