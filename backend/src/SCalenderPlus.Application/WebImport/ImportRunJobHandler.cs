using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.WebImport;

namespace SCalenderPlus.Application.WebImport;

/// <param name="ScheduleId">Must equal the source's <see cref="WebImportSource.ScheduleId"/>, else the job is obsolete.</param>
public sealed record ImportRunJob(Guid SourceId, Guid ScheduleId);

/// <summary>Plans the next run of a source; the <c>import.run</c> job is staged with the change of the source.</summary>
internal static class ImportSchedule
{
    public const string JobType = "import.run";

    public static void Plan(IJobScheduler jobs, WebImportSource source, Instant at)
    {
        source.ScheduleId = Guid.CreateVersion7();
        source.NextRunAt = at;
        jobs.Enqueue(JobType, new ImportRunJob(source.Id, source.ScheduleId), new EnqueueOptions(RunAt: at));
    }

    public static void Pause(WebImportSource source, string reason)
    {
        source.ScheduleId = Guid.CreateVersion7();
        source.NextRunAt = null;
        source.PausedReason = reason;
    }
}

/// <summary>
/// One run of an import source (docs/architecture/llm-import.md §1): fetch the page, read its events (embedded
/// schema.org data, else the language model), compare them with earlier runs, and put changes into the approval
/// queue — or publish sure ones, if the source allows it. Network calls happen outside the transaction; the result
/// is stored under the source's lock, and only if this is still the planned run. Every run plans the next one.
/// </summary>
internal sealed partial class ImportRunJobHandler(
    IAppDbContext db,
    AccessFence fence,
    CalendarAccessLoader access,
    EventQueryService queries,
    IEntitlementService entitlements,
    IOptions<PlansOptions> plans,
    IOptions<ImportOptions> options,
    IWebPageFetcher fetcher,
    ILlmExtractor llm,
    IOptions<LlmOptions> llmOptions,
    ImportPublisher publisher,
    ImportApprovers approvers,
    IJobScheduler jobs,
    IClock clock,
    ILogger<ImportRunJobHandler> logger) : JobHandler<ImportRunJob>
{
    /// <summary>A usual number of entries below this says nothing about unusual runs.</summary>
    private const int MinUsualEntries = 4;

    public override string Type => ImportSchedule.JobType;

    protected override async Task HandleAsync(ImportRunJob payload, JobContext context, CancellationToken cancellationToken)
    {
        var source = await db.WebImportSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == payload.SourceId, cancellationToken).ConfigureAwait(false);
        if (source is null || source.IsPaused || source.ScheduleId != payload.ScheduleId)
        {
            return;
        }

        var (calendar, acl) = await access.FindAclAsync(source.CalendarId, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentJobFailureException("The calendar is gone.");
        var billingOwner = await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var limits = plans.Value.For((await entitlements.GetAsync(billingOwner, cancellationToken).ConfigureAwait(false)).ImportPlan).Import;
        var mayConfigure = await MayConfigureAsync(source, acl, cancellationToken).ConfigureAwait(false);

        var run = new ImportRun { Id = Guid.CreateVersion7(), SourceId = source.Id, BillingOwnerId = billingOwner, StartedAt = clock.Now() };
        PageResult? page = null;
        var skip = !options.Value.Enabled || calendar.FrozenAt is not null;
        if (mayConfigure && !skip)
        {
            try
            {
                page = await ReadAsync(source, run, limits, cancellationToken).ConfigureAwait(false);
            }
            catch (ImportFailedException ex)
            {
                run.Status = ImportRunStatus.Failed;
                run.Error = ex.Code;
                LogFailed(logger, source.Id, ex.Code, ex);
            }
#pragma warning disable CA1031 // Any page may break a parser: the run fails visibly and the schedule goes on.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                run.Status = ImportRunStatus.Failed;
                run.Error = ImportRunErrors.Internal;
                LogFailed(logger, source.Id, ImportRunErrors.Internal, ex);
            }
        }

        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(source.Id, ct).ConfigureAwait(false);
            var current = await db.WebImportSources.Include(s => s.Approvers).SingleOrDefaultAsync(s => s.Id == source.Id, ct).ConfigureAwait(false);
            if (current is null || current.IsPaused || current.ScheduleId != payload.ScheduleId)
            {
                return false; // changed while the page was read: that change planned its own run
            }

            // Decided again: access may have changed while the page was read.
            await fence.ForWriteAsync(current.CreatedBy, current.CalendarId, ct).ConfigureAwait(false);
            if (await access.FindAclAsync(current.CalendarId, ct).ConfigureAwait(false) is not { } now)
            {
                return false;
            }

            (calendar, acl) = now;
            if (!await MayConfigureAsync(current, acl, ct).ConfigureAwait(false))
            {
                ImportSchedule.Pause(current, WebImportSource.PausedCreatorLostAccess);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return true;
            }

            if (!skip && calendar.FrozenAt is null && (page is not null || run.Error is not null))
            {
                if (page is not null)
                {
                    await StoreAsync(current, calendar, run, page, limits, ct).ConfigureAwait(false);
                }

                run.FinishedAt = clock.Now();
                db.ImportRuns.Add(run);
            }

            PlanNext(current, run, limits);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> MayConfigureAsync(WebImportSource source, CalendarAcl acl, CancellationToken cancellationToken) =>
        (await access.CalendarLevelsAsync([source.CreatedBy], acl, cancellationToken).ConfigureAwait(false))[source.CreatedBy] >= CalendarLevel.Manage;

    /// <param name="Entries">Null: the page did not change.</param>
    private sealed record PageResult(NormalizedEntries? Entries, string? ContentHash, string? ETag, Instant? LastModified, bool Complete);

    private async Task<PageResult> ReadAsync(WebImportSource source, ImportRun run, ImportLimitOptions limits, CancellationToken cancellationToken)
    {
        var page = await fetcher.FetchAsync(new Uri(source.Url), source.HttpETag, source.HttpLastModified, cancellationToken).ConfigureAwait(false);
        if (page.Content is null)
        {
            run.Status = ImportRunStatus.Unchanged;
            return new PageResult(null, source.LastContentHash, source.HttpETag, source.HttpLastModified, true);
        }

        var content = PageReader.Read(page.Content, page.FinalUrl);
        var structured = content.StructuredEvents.Count > 0;
        var hash = ImportText.Hash([content.Text, .. content.StructuredEvents.Select(e => e.ToString())]);
        if (hash == source.LastContentHash)
        {
            run.Status = ImportRunStatus.Unchanged;
            return new PageResult(null, hash, page.ETag, page.LastModified, true);
        }

        // Free-text wishes ("only home games") need a model; without one the embedded events are better than nothing.
        structured &= source.Hints is null || llmOptions.Value.Provider == LlmProvider.None;
        IReadOnlyList<ExtractedEvent> events;
        var more = false;
        if (structured)
        {
            run.Path = ImportPath.JsonLd;
            events = content.StructuredEvents;
        }
        else
        {
            if (content.Text.Length == 0)
            {
                throw new ImportFailedException(ImportRunErrors.NoContent, "The page has no readable text.");
            }

            await EnsureQuotaAsync(run, limits, cancellationToken).ConfigureAwait(false);
            var (text, truncated) = PageReader.Truncate(content.Text, llmOptions.Value.MaxInputCharacters);
            var today = clock.GetCurrentInstant().InZone(DateTimeZoneProviders.Tzdb[source.TimeZone]).Date;
            var result = await llm.ExtractAsync(new ExtractionRequest(text, page.FinalUrl, source.TimeZone, today, source.Hints), cancellationToken).ConfigureAwait(false);
            (run.Path, run.Model, run.PromptVersion, run.TokensIn, run.TokensOut) = (ImportPath.Llm, result.Model, ExtractionPrompt.Version, result.TokensIn, result.TokensOut);
            events = result.Events;
            more = truncated || result.HasMoreEvents;
        }

        var entries = ImportNormalizer.Normalize(events, source, page.FinalUrl, clock.GetCurrentInstant(), limits.EventsPerRun ?? int.MaxValue);
        (run.Found, run.Skipped, run.Incomplete) = (entries.Items.Count, entries.Skipped, more || entries.Truncated);
        return new PageResult(entries, hash, page.ETag, page.LastModified, !run.Incomplete);
    }

    private async Task EnsureQuotaAsync(ImportRun run, ImportLimitOptions limits, CancellationToken cancellationToken)
    {
        if (limits.LlmRunsPerMonth is not { } max)
        {
            return;
        }

        var today = run.StartedAt.InUtc().Date;
        var monthStart = new LocalDate(today.Year, today.Month, 1).AtStartOfDayInZone(DateTimeZone.Utc).ToInstant();
        var used = await db.ImportRuns.CountAsync(r => r.BillingOwnerId == run.BillingOwnerId && r.Path == ImportPath.Llm && r.StartedAt >= monthStart, cancellationToken).ConfigureAwait(false);
        if (used >= max)
        {
            throw new ImportFailedException(ImportRunErrors.QuotaExceeded, $"The plan's {max} runs of this month are used up.");
        }
    }

    private async Task StoreAsync(WebImportSource source, Calendar calendar, ImportRun run, PageResult page, ImportLimitOptions limits, CancellationToken cancellationToken)
    {
        var now = clock.Now();
        var pending = await db.ImportCandidates.Where(c => c.SourceId == source.Id && c.State == ImportCandidateState.Pending).ToListAsync(cancellationToken).ConfigureAwait(false);
        var rejected = (await db.ImportCandidates.AsNoTracking()
                .Where(c => c.SourceId == source.Id && c.State == ImportCandidateState.Rejected && c.EndsAt > now)
                .OrderBy(c => c.ReviewedAt).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(c => c.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Original, StringComparer.Ordinal);
        var items = await db.ImportItems.Where(i => i.SourceId == source.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var events = (await queries.ForLifecycleAsync([.. items.Select(i => i.EventId)], [calendar.Id], cancellationToken).ConfigureAwait(false))
            .Where(e => !e.IsDeleted).ToDictionary(e => e.Id);
        var known = items.Select(i => events.TryGetValue(i.EventId, out var ev)
            ? new KnownItem(i, ImportedEvent.Of(ev), ev.StartUtc, ev.IsSeries)
            : new KnownItem(i, null, null, false)).ToList();

        IReadOnlyList<PlannedChange> changes;
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (page.Entries is { } entries)
        {
            var unusual = await IsUnusualAsync(source.Id, entries.Items.Count, cancellationToken).ConfigureAwait(false);
            var complete = page.Complete && !unusual;
            var autoPublish = source.Approval == ImportApproval.WhenUnsure && limits.AutoPublish;
            changes = ImportPlanner.Plan(new PlannerInput(entries.Items, known, rejected, await NearbyAsync(calendar.Id, entries.Items, cancellationToken).ConfigureAwait(false), complete, unusual, autoPublish, now));
            if (!complete)
            {
                var listed = entries.Items.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
                keep.UnionWith(pending.Where(p => !listed.Contains(p.Key)).Select(p => p.Key));
            }
        }
        else
        {
            changes = ImportPlanner.PlanMissing([.. known.Where(k => k.Item.MissedRuns > 0)], rejected, now);
            keep.UnionWith(pending.Select(p => p.Key));
        }

        var waiting = new List<ImportCandidate>();
        var pendingByKey = pending.ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var change in changes)
        {
            pendingByKey.Remove(change.Key, out var candidate);
            if (candidate is not null && !change.Publish && candidate.Action == change.Action && candidate.EventId == change.EventId
                && candidate.Original.DifferencesTo(change.Original) is ImportFields.None or ImportFields.Description)
            {
                candidate.RunId = run.Id; // still waiting, nothing new to tell (keeps an approver's edits)
                continue;
            }

            if (candidate is null)
            {
                candidate = new ImportCandidate { Id = Guid.CreateVersion7(), SourceId = source.Id, Key = change.Key, CreatedAt = now };
                db.ImportCandidates.Add(candidate);
            }

            candidate.RunId = run.Id;
            candidate.Action = change.Action;
            candidate.Proposed = change.Proposed;
            candidate.Original = change.Original;
            candidate.Fields = change.Fields;
            candidate.Confidence = change.Confidence;
            candidate.EventId = change.EventId;
            candidate.DuplicateOfEventId = change.DuplicateOfEventId;
            candidate.EndsAt = change.Proposed.ToTimes()?.EndUtc ?? now;
            candidate.UpdatedAt = now;
            if (change.Publish)
            {
                var item = change.EventId is null ? null : items.Single(i => i.EventId == change.EventId);
                candidate.EventId = await publisher.PublishAsync(source, calendar, candidate, item, run.BillingOwnerId, cancellationToken).ConfigureAwait(false);
                candidate.State = ImportCandidateState.Published;
                run.Published++;
            }
            else
            {
                waiting.Add(candidate);
            }
        }

        foreach (var candidate in pendingByKey.Values.Where(p => p.EndsAt <= now || !keep.Contains(p.Key)))
        {
            candidate.State = ImportCandidateState.Obsolete;
            candidate.UpdatedAt = now;
        }

        run.Pending = waiting.Count;
        (source.LastContentHash, source.HttpETag, source.HttpLastModified) = (page.ContentHash, page.ETag, page.LastModified);
        if (waiting.Count > 0)
        {
            await approvers.NotifyAsync(source, calendar, [.. waiting.OrderBy(w => w.EndsAt)], cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>More than three times as many, or less than a third, of the median of the last five runs.</summary>
    private async Task<bool> IsUnusualAsync(Guid sourceId, int found, CancellationToken cancellationToken)
    {
        var last = await db.ImportRuns.AsNoTracking()
            .Where(r => r.SourceId == sourceId && r.Status == ImportRunStatus.Succeeded)
            .OrderByDescending(r => r.StartedAt).Take(5).Select(r => r.Found)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (last.Count == 0)
        {
            return false;
        }

        var usual = last.Order().ElementAt(last.Count / 2);
        return usual >= MinUsualEntries && (found > usual * 3 || found * 3 < usual);
    }

    private async Task<IReadOnlyList<NearbyEvent>> NearbyAsync(Guid calendarId, IReadOnlyList<NormalizedEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var margin = Duration.FromDays(1);
        var events = await queries.ForDuplicateCheckAsync(calendarId, entries.Min(e => e.Times.StartUtc) - margin, entries.Max(e => e.Times.StartUtc) + margin, cancellationToken).ConfigureAwait(false);
        return [.. events.Select(e => new NearbyEvent(e.Id, e.Title, ImportPlanner.DateOf(e.Times)))];
    }

    private void PlanNext(WebImportSource source, ImportRun run, ImportLimitOptions limits)
    {
        var interval = Duration.FromHours(Math.Max(source.IntervalHours, limits.MinIntervalHours));
        if (run.Status != ImportRunStatus.Failed || run.Error == ImportRunErrors.QuotaExceeded)
        {
            source.ConsecutiveFailures = 0;
            ImportSchedule.Plan(jobs, source, clock.Now() + interval);
            return;
        }

        source.ConsecutiveFailures++;
        if (source.ConsecutiveFailures >= WebImportSource.MaxConsecutiveFailures)
        {
            ImportSchedule.Pause(source, WebImportSource.PausedTooManyFailures);
            return;
        }

        var backoff = Duration.FromHours(1 << source.ConsecutiveFailures);
        ImportSchedule.Plan(jobs, source, clock.Now() + Duration.Min(interval, backoff));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Import source {SourceId} failed: {Code}")]
    private static partial void LogFailed(ILogger logger, Guid sourceId, string code, Exception exception);
}
