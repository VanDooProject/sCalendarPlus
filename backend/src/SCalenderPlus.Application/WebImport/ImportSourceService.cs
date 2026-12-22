using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Time;
using SCalenderPlus.Core.WebImport;
using CalendarAccess = SCalenderPlus.Application.Calendars.CalendarAccess;

namespace SCalenderPlus.Application.WebImport;

public sealed record ApproverInput(Principal Principal, bool Notify);

/// <summary>Settings of a source; null members keep their value on update (and take the default on create).</summary>
/// <param name="Hints">Empty removes them.</param>
/// <param name="Approvers">Replaces the whole list; empty = the calendar's managers.</param>
/// <param name="Paused">True pauses, false resumes (and runs soon).</param>
public sealed record ImportSourceInput(
    string? Name = null,
    string? Url = null,
    int? IntervalHours = null,
    string? TimeZone = null,
    string? Hints = null,
    ImportApproval? Approval = null,
    IReadOnlyList<ApproverInput>? Approvers = null,
    bool? Paused = null);

public sealed record ApproverView(ImportApprover Approver, string Name);

/// <param name="PendingCount">Entries waiting for approval.</param>
public sealed record ImportSourceView(WebImportSource Source, IReadOnlyList<ApproverView> Approvers, ImportRun? LastRun, int PendingCount);

/// <summary>Import sources of a calendar (docs/architecture/llm-import.md §2), for its managers.</summary>
public sealed class ImportSourceService(
    IAppDbContext db,
    AccessFence fence,
    CalendarAccessLoader access,
    IEntitlementService entitlements,
    IOptions<PlansOptions> plans,
    IOptions<ImportOptions> options,
    IUserDirectory users,
    IJobScheduler jobs,
    IAuditLog audit,
    IClock clock)
{
    public const int MaxIntervalHours = 24 * 31;
    private const int DefaultIntervalHours = 24 * 7;
    private const int MaxRunsListed = 20;

    public async Task<IReadOnlyList<ImportSourceView>> ListAsync(Guid actorId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false);
        var sources = await db.WebImportSources.AsNoTracking().Include(s => s.Approvers).Where(s => s.CalendarId == calendarId).OrderBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return await ViewsAsync(sources, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the source and runs it right away: its entries wait for approval like those of every run.</summary>
    /// <param name="termsAccepted">The actor confirms that they may import the page.</param>
    public async Task<ImportSourceView> CreateAsync(Guid actorId, Guid calendarId, ImportSourceInput input, bool termsAccepted, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!termsAccepted)
        {
            throw Validation.Failed("termsAccepted", "Confirm that you may import this page.");
        }

        var source = await db.InTransactionAsync(async ct =>
        {
            await fence.ForWriteAsync(actorId, calendarId, ct).ConfigureAwait(false);
            var calendar = await access.RequireAsync(actorId, calendarId, CalendarAction.ConfigureImport, cancellationToken: ct).ConfigureAwait(false);
            EnsureNotFrozen(calendar);
            var billingOwner = await CalendarAudit.BillingSubjectAsync(db, calendar.Calendar, ct).ConfigureAwait(false);
            await db.LockAsync(billingOwner, ct).ConfigureAwait(false);
            var (plan, limits) = await LimitsAsync(billingOwner, ct).ConfigureAwait(false);
            if (limits.Sources is { } max)
            {
                var used = await db.WebImportSources.CountAsync(
                    s => db.Calendars.Any(c => c.Id == s.CalendarId
                        && (c.OwnerUserId == billingOwner || db.Groups.Any(g => g.Id == c.OwnerGroupId && g.OwnerUserId == billingOwner))),
                    ct).ConfigureAwait(false);
                if (used >= max)
                {
                    throw ImportErrors.TooManySources(plan, max, used);
                }
            }

            var now = clock.Now();
            var created = new WebImportSource
            {
                Id = Guid.CreateVersion7(),
                CalendarId = calendarId,
                CreatedBy = actorId,
                TimeZone = calendar.Calendar.DefaultTimeZone,
                IntervalHours = Math.Max(DefaultIntervalHours, limits.MinIntervalHours),
                TermsAcceptedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            };
            Apply(created, input with { Url = input.Url ?? string.Empty, Paused = null }, limits);
            await SetApproversAsync(created, input.Approvers ?? [], calendar, ct).ConfigureAwait(false);
            db.WebImportSources.Add(created);
            ImportSchedule.Plan(jobs, created, now);
            audit.Record(ImportAuditActions.Created, ImportAuditActions.ResourceType, created.Id.ToString(), null, State(created), billingOwner);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return created;
        }, cancellationToken).ConfigureAwait(false);
        return (await ViewsAsync([source], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <param name="precondition">Checks If-Match against the current state (after authorization); throws to refuse.</param>
    public async Task<ImportSourceView> UpdateAsync(Guid actorId, Guid sourceId, ImportSourceInput input, Action<WebImportSource>? precondition = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var source = await db.InTransactionAsync(async ct =>
        {
            var (current, calendar) = await LoadAsync(actorId, sourceId, ct).ConfigureAwait(false);
            precondition?.Invoke(current);
            EnsureNotFrozen(calendar);
            var billingOwner = await CalendarAudit.BillingSubjectAsync(db, calendar.Calendar, ct).ConfigureAwait(false);
            var (_, limits) = await LimitsAsync(billingOwner, ct).ConfigureAwait(false);
            var before = State(current);
            var (url, zone, hints, interval) = (current.Url, current.TimeZone, current.Hints, current.IntervalHours);
            Apply(current, input, limits);
            if (input.Approvers is not null)
            {
                await SetApproversAsync(current, input.Approvers, calendar, ct).ConfigureAwait(false);
            }

            var contentChanged = url != current.Url || zone != current.TimeZone || hints != current.Hints;
            if (contentChanged)
            {
                (current.LastContentHash, current.HttpETag, current.HttpLastModified) = (null, null, null); // read the page again
            }

            var now = clock.Now();
            if (input.Paused == true && !current.IsPaused)
            {
                ImportSchedule.Pause(current, WebImportSource.PausedByUser);
            }
            else if (input.Paused == false && current.IsPaused)
            {
                current.PausedReason = null;
                current.ConsecutiveFailures = 0;
                current.CreatedBy = actorId; // whoever resumes it answers for it (the creator may have lost access)
                ImportSchedule.Plan(jobs, current, now);
            }
            else if (!current.IsPaused && contentChanged)
            {
                ImportSchedule.Plan(jobs, current, now);
            }
            else if (!current.IsPaused && interval != current.IntervalHours)
            {
                ImportSchedule.Plan(jobs, current, now + Duration.FromHours(current.IntervalHours));
            }

            var after = State(current);
            if (before != after)
            {
                current.UpdatedAt = now;
                audit.Record(ImportAuditActions.Updated, ImportAuditActions.ResourceType, current.Id.ToString(), before, after, billingOwner);
            }

            await SaveAsync(ct).ConfigureAwait(false);
            return current;
        }, cancellationToken).ConfigureAwait(false);
        return (await ViewsAsync([source], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Deletes the source with its queue. Events that were already imported stay.</summary>
    public async Task DeleteAsync(Guid actorId, Guid sourceId, Action<WebImportSource>? precondition = null, CancellationToken cancellationToken = default) =>
        await db.InTransactionAsync(async ct =>
        {
            var (source, calendar) = await LoadAsync(actorId, sourceId, ct).ConfigureAwait(false);
            precondition?.Invoke(source);
            audit.Record(ImportAuditActions.Deleted, ImportAuditActions.ResourceType, source.Id.ToString(), State(source), null, await CalendarAudit.BillingSubjectAsync(db, calendar.Calendar, ct).ConfigureAwait(false));
            db.WebImportSources.Remove(source);
            await SaveAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>Runs the source now instead of at its next time (at most once per minute).</summary>
    public async Task RunNowAsync(Guid actorId, Guid sourceId, CancellationToken cancellationToken = default) =>
        await db.InTransactionAsync(async ct =>
        {
            var (source, calendar) = await LoadAsync(actorId, sourceId, ct).ConfigureAwait(false);
            EnsureNotFrozen(calendar);
            if (source.IsPaused)
            {
                throw ImportErrors.Paused();
            }

            var now = clock.Now();
            var lastStart = await db.ImportRuns.Where(r => r.SourceId == sourceId).MaxAsync(r => (Instant?)r.StartedAt, ct).ConfigureAwait(false);
            var earliest = lastStart is { } last ? Instant.Max(now, last + Duration.FromMinutes(1)) : now;
            if (source.NextRunAt > earliest)
            {
                ImportSchedule.Plan(jobs, source, earliest);
                await SaveAsync(ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>The last runs, newest first.</summary>
    public async Task<IReadOnlyList<ImportRun>> RunsAsync(Guid actorId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        await LoadAsync(actorId, sourceId, cancellationToken, track: false).ConfigureAwait(false);
        return await db.ImportRuns.AsNoTracking().Where(r => r.SourceId == sourceId).OrderByDescending(r => r.StartedAt).Take(MaxRunsListed).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(WebImportSource Source, CalendarAccess Calendar)> LoadAsync(Guid actorId, Guid sourceId, CancellationToken cancellationToken, bool track = true)
    {
        if (track)
        {
            await db.LockAsync(sourceId, cancellationToken).ConfigureAwait(false); // a run may be storing its result
        }

        var sources = db.WebImportSources.Include(s => s.Approvers).AsQueryable();
        var source = await (track ? sources : sources.AsNoTracking()).SingleOrDefaultAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw ImportErrors.SourceNotFound();
        if (track)
        {
            await fence.ForWriteAsync(actorId, source.CalendarId, cancellationToken).ConfigureAwait(false);
        }

        return (source, await access.RequireAsync(actorId, source.CalendarId, CalendarAction.ConfigureImport, cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    private void Apply(WebImportSource source, ImportSourceInput input, ImportLimitOptions limits)
    {
        source.Url = input.Url is null ? source.Url : ValidUrl(input.Url);
        if (input.Name is not null || source.Name.Length == 0)
        {
            var name = input.Name?.Trim() is { Length: > 0 } given ? given : new Uri(source.Url).Host;
            source.Name = name.Length <= WebImportSource.NameMaxLength ? name : throw Validation.Failed("name", $"At most {WebImportSource.NameMaxLength} characters.");
        }

        if (input.TimeZone is not null)
        {
            source.TimeZone = TimeZoneIds.IsValid(input.TimeZone) ? input.TimeZone : throw EventErrors.TimeZoneInvalid("timeZone", input.TimeZone);
        }

        if (input.Hints is not null)
        {
            source.Hints = EventService.Optional(input.Hints, WebImportSource.HintsMaxLength, "hints");
        }

        if (input.IntervalHours is { } hours && hours != source.IntervalHours)
        {
            source.IntervalHours = hours is < 1 or > MaxIntervalHours ? throw Validation.Failed("intervalHours", $"Use 1 to {MaxIntervalHours} hours.")
                : hours < limits.MinIntervalHours ? throw ImportErrors.NotInPlan("import_interval", $"This calendar's plan imports at most every {limits.MinIntervalHours} hours.")
                : hours;
        }

        if (input.Approval is { } approval && approval != source.Approval)
        {
            source.Approval = approval != ImportApproval.WhenUnsure || limits.AutoPublish
                ? approval
                : throw ImportErrors.NotInPlan("import_auto_publish", "In this calendar's plan every imported entry needs approval.");
        }
    }

    private string ValidUrl(string value)
    {
        var url = value.Trim();
        if (url.Length > WebImportSource.UrlMaxLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.', StringComparison.Ordinal))
        {
            throw Validation.Failed("url", "Use the public address of a web page, like https://www.example.com/events.");
        }

        return options.Value.IsBlocked(uri.Host) ? throw Validation.Failed("url", "This website may not be imported.") : new UriBuilder(uri) { Fragment = string.Empty }.Uri.AbsoluteUri;
    }

    private async Task SetApproversAsync(WebImportSource source, IReadOnlyList<ApproverInput> inputs, CalendarAccess calendar, CancellationToken cancellationToken)
    {
        if (inputs.Count > WebImportSource.MaxApprovers)
        {
            throw Validation.Failed("approvers", $"At most {WebImportSource.MaxApprovers} approvers.");
        }

        if (inputs.DistinctBy(a => (a.Principal.Type, a.Principal.Id)).Count() != inputs.Count)
        {
            throw Validation.Failed("approvers", "Name every person and group only once.");
        }

        // Someone already chosen may stay although they lost access since (they cannot approve then).
        var added = inputs.Where(a => !source.Approvers.Any(e => e.Principal == a.Principal)).Select(a => a.Principal).ToList();
        var levels = await access.CalendarLevelsAsync([.. added.Where(p => p.Type == PrincipalType.User).Select(p => p.Id!.Value)], calendar.Acl, cancellationToken).ConfigureAwait(false);
        foreach (var principal in added)
        {
            var id = principal.Id!.Value;
            var allowed = principal.Type == PrincipalType.User
                ? levels[id] >= CalendarLevel.Read
                : id == calendar.Calendar.OwnerGroupId || calendar.Grants.Any(g => g.PrincipalType == PrincipalType.Group && g.PrincipalId == id && g.Level >= CalendarLevel.Read);
            if (!allowed)
            {
                throw Validation.Failed("approvers", "Approvers must be able to read this calendar: share it with them first.");
            }
        }

        foreach (var removed in source.Approvers.Where(e => !inputs.Any(i => i.Principal == e.Principal)).ToList())
        {
            source.Approvers.Remove(removed);
        }

        foreach (var input in inputs)
        {
            if (source.Approvers.FirstOrDefault(e => e.Principal == input.Principal) is { } existing)
            {
                existing.Notify = input.Notify;
                continue;
            }

            var approver = ImportApprover.For(source.Id, input.Principal, input.Notify);
            source.Approvers.Add(approver);
            db.ImportApprovers.Add(approver);
        }
    }

    private async Task<(Core.Entitlements.Plan Plan, ImportLimitOptions Limits)> LimitsAsync(Guid billingOwner, CancellationToken cancellationToken)
    {
        var plan = (await entitlements.GetAsync(billingOwner, cancellationToken).ConfigureAwait(false)).ImportPlan;
        return (plan, plans.Value.For(plan).Import);
    }

    private static void EnsureNotFrozen(CalendarAccess calendar)
    {
        if (calendar.Calendar.FrozenAt is not null)
        {
            throw CalendarErrors.Frozen();
        }
    }

    private async Task<IReadOnlyList<ImportSourceView>> ViewsAsync(List<WebImportSource> sources, CancellationToken cancellationToken)
    {
        var ids = sources.Select(s => s.Id).ToList();
        var now = clock.Now();
        var approvers = sources.SelectMany(s => s.Approvers).ToList();
        var people = await users.GetAsync([.. approvers.Where(a => a.PrincipalType == PrincipalType.User).Select(a => a.PrincipalId).Distinct()], cancellationToken).ConfigureAwait(false);
        var groupIds = approvers.Where(a => a.PrincipalType == PrincipalType.Group).Select(a => a.PrincipalId).Distinct().ToList();
        var groups = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, cancellationToken).ConfigureAwait(false);
        var pending = await db.ImportCandidates.AsNoTracking()
            .Where(c => ids.Contains(c.SourceId) && c.State == ImportCandidateState.Pending && c.EndsAt > now)
            .GroupBy(c => c.SourceId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken).ConfigureAwait(false);
        var views = new List<ImportSourceView>(sources.Count);
        foreach (var source in sources)
        {
            var lastRun = await db.ImportRuns.AsNoTracking().Where(r => r.SourceId == source.Id).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            views.Add(new ImportSourceView(
                source,
                [.. source.Approvers.OrderBy(a => a.Id).Select(a => new ApproverView(a, a.PrincipalType == PrincipalType.User
                    ? people.TryGetValue(a.PrincipalId, out var user) ? user.DisplayName : string.Empty
                    : groups.GetValueOrDefault(a.PrincipalId, string.Empty)))],
                lastRun,
                pending.GetValueOrDefault(source.Id)));
        }

        return views;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw ImportErrors.Changed();
        }
    }

    private static SourceState State(WebImportSource s) =>
        new(s.CalendarId, s.Name, s.Url, s.IntervalHours, s.TimeZone, s.Hints, s.Approval.ToString(), s.PausedReason,
            string.Join(", ", s.Approvers.Select(a => $"{a.Principal}{(a.Notify ? string.Empty : " (silent)")}").Order(StringComparer.Ordinal)));

    internal sealed record SourceState(Guid CalendarId, string Name, string Url, int IntervalHours, string TimeZone, string? Hints, string Approval, string? PausedReason, string Approvers);
}
