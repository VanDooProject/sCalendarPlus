using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.WebImport;

namespace SCalenderPlus.Application.WebImport;

/// <param name="Current">The event an update or cancellation changes, as it is now.</param>
/// <param name="DuplicateOf">The event that looks like the same one, if the approver may read it.</param>
public sealed record ImportCandidateView(ImportCandidate Candidate, WebImportSource Source, Calendar Calendar, ImportedEvent? Current, Event? DuplicateOf);

/// <param name="Error">Why nothing was changed (<see cref="ErrorCodes"/>); null = decided.</param>
public sealed record DecisionResult(Guid Id, string? Error);

/// <summary>
/// The approval queue (docs/architecture/llm-import.md §7). A source's approvers are the calendar's managers and the
/// users and groups it names (<see cref="WebImportSource.CanApprove"/>), decided anew on every call; everybody else gets
/// <c>404</c>. One approval is enough. Changes of an event that is hidden from an approver by its own permissions are
/// left out for them. Accepting writes the event although the approver may only read the calendar: that is the right
/// the source gives them, for exactly this entry.
/// </summary>
public sealed class ImportReviewService(IAppDbContext db, AccessFence fence, CalendarAccessLoader access, EventQueryService queries, ImportPublisher publisher, IAuditLog audit, IClock clock)
{
    public const int MaxDecisions = 200;

    /// <summary>The entries waiting for the actor's approval, oldest run first (entries of one run in no particular order).</summary>
    /// <param name="sourceId">Only of this source.</param>
    public async Task<Page<ImportCandidateView>> ListAsync(Guid actorId, Guid? sourceId, PageRequest page, CancellationToken cancellationToken = default)
    {
        var sources = await SourcesAsync(actorId, cancellationToken).ConfigureAwait(false);
        var ids = sources.Keys.Where(id => sourceId is null || id == sourceId).ToList();
        var after = page.After;
        var views = new List<ImportCandidateView>();
        while (views.Count <= page.Limit)
        {
            var waiting = Waiting(ids);
            if (after is { } last)
            {
                waiting = waiting.Where(c => c.Id > last);
            }

            var batch = await waiting.OrderBy(c => c.Id).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
            views.AddRange(await ViewsAsync(actorId, batch, sources, cancellationToken).ConfigureAwait(false));
            if (batch.Count <= page.Limit)
            {
                break;
            }

            after = batch[^1].Id;
        }

        return page.ToPage([.. views.Take(page.Limit + 1)], v => v.Candidate.Id);
    }

    /// <summary>How many entries wait for the actor.</summary>
    public async Task<int> CountAsync(Guid actorId, CancellationToken cancellationToken = default)
    {
        var sources = await SourcesAsync(actorId, cancellationToken).ConfigureAwait(false);
        if (sources.Count == 0)
        {
            return 0;
        }

        var ids = sources.Keys.ToList();
        var news = await Waiting(ids).CountAsync(c => c.Action == ImportAction.Create, cancellationToken).ConfigureAwait(false);
        var changed = await Waiting(ids).Where(c => c.Action != ImportAction.Create).Select(c => c.EventId!.Value).ToListAsync(cancellationToken).ConfigureAwait(false);
        var readable = await queries.ReadableAsync(actorId, changed, cancellationToken).ConfigureAwait(false);
        return news + changed.Count(readable.ContainsKey);
    }

    /// <summary>Changes what will be written when the entry is accepted.</summary>
    /// <param name="precondition">Checks If-Match against the current state (after authorization); throws to refuse.</param>
    public async Task<ImportCandidateView> EditAsync(Guid actorId, Guid candidateId, EventDetails details, EventTimeInput? start, EventTimeInput? end, Action<ImportCandidateView>? precondition = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(details);
        return await db.InTransactionAsync(async ct =>
        {
            var view = await RequireAsync(actorId, candidateId, ct).ConfigureAwait(false);
            precondition?.Invoke(view);
            var candidate = view.Candidate;
            if (candidate.State != ImportCandidateState.Pending)
            {
                throw ImportErrors.AlreadyDecided();
            }

            if (candidate.Action == ImportAction.Cancel)
            {
                throw Validation.Failed("action", "A cancellation can only be accepted or rejected.");
            }

            // The event rules (lengths, zones, link) apply to edits as they do to events.
            var draft = new Event();
            draft.SetTimes(candidate.Proposed.ToTimes()!);
            (draft.Title, draft.Location, draft.Description, draft.Url, draft.Status) = (candidate.Proposed.Title, candidate.Proposed.Location, candidate.Proposed.Description, candidate.Proposed.Url, candidate.Proposed.Status);
            if (start is not null || end is not null)
            {
                draft.SetTimes(EventService.ParseTimes(start ?? EventService.StartInput(draft.Times), end ?? EventService.EndInput(draft.Times, start is null), view.Source.TimeZone));
            }

            draft.Title = details.Title is null ? draft.Title : EventService.ValidTitle(details.Title);
            EventService.ApplyOptionalDetails(draft, details);
            var edited = ImportedEvent.Of(draft);
            candidate.Fields |= candidate.Proposed.DifferencesTo(edited);
            candidate.Proposed = edited;
            candidate.EndsAt = draft.EndUtc;
            candidate.UpdatedAt = clock.Now();
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return view;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Accepts (writes to the calendar) or rejects entries. Each is decided on its own: one that cannot be decided
    /// any more does not hold up the others.
    /// </summary>
    public async Task<IReadOnlyList<DecisionResult>> DecideAsync(Guid actorId, IReadOnlyCollection<Guid> candidateIds, bool accept, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidateIds);
        if (candidateIds.Count is 0 or > MaxDecisions)
        {
            throw Validation.Failed("ids", $"Give 1 to {MaxDecisions} entries.");
        }

        var results = new List<DecisionResult>(candidateIds.Count);
        foreach (var id in candidateIds.Distinct())
        {
            try
            {
                await db.InTransactionAsync(ct => DecideAsync(actorId, id, accept, ct), cancellationToken).ConfigureAwait(false);
                results.Add(new DecisionResult(id, null));
            }
            catch (AppException ex)
            {
                results.Add(new DecisionResult(id, ex.Code)); // thrown before anything is staged
            }
        }

        return results;
    }

    private async Task<bool> DecideAsync(Guid actorId, Guid candidateId, bool accept, CancellationToken cancellationToken)
    {
        var view = await RequireAsync(actorId, candidateId, cancellationToken).ConfigureAwait(false);
        var candidate = view.Candidate;
        if (candidate.State != ImportCandidateState.Pending)
        {
            throw ImportErrors.AlreadyDecided();
        }

        var billingOwner = await CalendarAudit.BillingSubjectAsync(db, view.Calendar, cancellationToken).ConfigureAwait(false);
        if (accept)
        {
            if (view.Calendar.FrozenAt is not null)
            {
                throw CalendarErrors.Frozen();
            }

            var item = candidate.EventId is { } eventId
                ? await db.ImportItems.SingleOrDefaultAsync(i => i.SourceId == candidate.SourceId && i.EventId == eventId, cancellationToken).ConfigureAwait(false) ?? throw ImportErrors.EventGone()
                : null;
            candidate.EventId = await publisher.PublishAsync(view.Source, view.Calendar, candidate, item, billingOwner, cancellationToken).ConfigureAwait(false);
        }

        candidate.State = accept ? ImportCandidateState.Accepted : ImportCandidateState.Rejected;
        candidate.ReviewedBy = actorId;
        candidate.ReviewedAt = candidate.UpdatedAt = clock.Now();
        audit.Record(
            accept ? ImportAuditActions.Accepted : ImportAuditActions.Rejected,
            ImportAuditActions.ResourceType,
            candidate.SourceId.ToString(),
            null,
            new DecisionState(candidate.Id, candidate.Action.ToString(), candidate.Original.Title, candidate.Original.Start, candidate.EventId),
            billingOwner);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The tracked entry under its source's lock and the <see cref="AccessFence"/>; <c>404</c> unless the actor may approve it.</summary>
    private async Task<ImportCandidateView> RequireAsync(Guid actorId, Guid candidateId, CancellationToken cancellationToken)
    {
        var source = await db.WebImportSources.Where(s => db.ImportCandidates.Any(c => c.Id == candidateId && c.SourceId == s.Id))
            .Select(s => new { s.Id, s.CalendarId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw ImportErrors.CandidateNotFound();
        await db.LockAsync(source.Id, cancellationToken).ConfigureAwait(false);
        await fence.ForWriteAsync(actorId, source.CalendarId, cancellationToken).ConfigureAwait(false);
        var candidate = await db.ImportCandidates.SingleOrDefaultAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false)
            ?? throw ImportErrors.CandidateNotFound();
        var sources = await SourcesAsync(actorId, cancellationToken, source.Id).ConfigureAwait(false);
        return (await ViewsAsync(actorId, [candidate], sources, cancellationToken).ConfigureAwait(false)).SingleOrDefault()
            ?? throw ImportErrors.CandidateNotFound();
    }

    private IQueryable<ImportCandidate> Waiting(List<Guid> sourceIds)
    {
        var now = clock.Now();
        return db.ImportCandidates.AsNoTracking().Where(c => sourceIds.Contains(c.SourceId) && c.State == ImportCandidateState.Pending && c.EndsAt > now);
    }

    /// <summary>The sources whose entries the actor may approve, by id.</summary>
    private async Task<IReadOnlyDictionary<Guid, (WebImportSource Source, Calendar Calendar)>> SourcesAsync(Guid actorId, CancellationToken cancellationToken, Guid? only = null)
    {
        var principal = await access.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var calendars = (await access.VisibleAsync(principal, cancellationToken: cancellationToken).ConfigureAwait(false))
            .Where(c => c.Level >= CalendarLevel.Read).ToDictionary(c => c.Calendar.Id);
        var calendarIds = calendars.Keys.ToList();
        var sources = await db.WebImportSources.AsNoTracking().Include(s => s.Approvers)
            .Where(s => calendarIds.Contains(s.CalendarId) && (only == null || s.Id == only))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return sources.Where(s => s.CanApprove(principal, calendars[s.CalendarId].Level)).ToDictionary(s => s.Id, s => (s, calendars[s.CalendarId].Calendar));
    }

    private async Task<IReadOnlyList<ImportCandidateView>> ViewsAsync(Guid actorId, List<ImportCandidate> candidates, IReadOnlyDictionary<Guid, (WebImportSource Source, Calendar Calendar)> sources, CancellationToken cancellationToken)
    {
        var eventIds = candidates.SelectMany(c => new[] { c.EventId, c.DuplicateOfEventId }).OfType<Guid>().ToHashSet();
        var readable = await queries.ReadableAsync(actorId, eventIds, cancellationToken).ConfigureAwait(false);
        var views = new List<ImportCandidateView>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var current = candidate.EventId is { } id ? readable.GetValueOrDefault(id) : null;
            if (sources.TryGetValue(candidate.SourceId, out var source) && (candidate.Action == ImportAction.Create || current is not null))
            {
                views.Add(new ImportCandidateView(
                    candidate,
                    source.Source,
                    source.Calendar,
                    current is null ? null : ImportedEvent.Of(current),
                    candidate.DuplicateOfEventId is { } duplicate ? readable.GetValueOrDefault(duplicate) : null));
            }
        }

        return views;
    }

    internal sealed record DecisionState(Guid EntryId, string Action, string Title, string Start, Guid? EventId);
}
