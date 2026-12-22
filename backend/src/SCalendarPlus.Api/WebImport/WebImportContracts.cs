using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using SCalendarPlus.Api.Calendars;
using SCalendarPlus.Api.Events;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.WebImport;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Core.WebImport;

namespace SCalendarPlus.Api.WebImport;

/// <summary>Who may approve a source's entries, besides the calendar's managers.</summary>
/// <param name="Name">Display name of the user, or name of the group; empty if they are gone.</param>
/// <param name="Notify">Whether they are told about new entries.</param>
public sealed record ImportApproverResponse(GrantPrincipalResponse Principal, string Name, bool Notify);

/// <param name="Status"><c>succeeded</c>, <c>unchanged</c> (the page is the same as last time) or <c>failed</c>.</param>
/// <param name="Error">Failed runs: <c>address_not_allowed</c>, <c>blocked_by_robots</c>, <c>unreachable</c>, <c>http_error</c>, <c>too_large</c>, <c>unsupported_content</c>, <c>is_calendar_file</c>, <c>no_content</c>, <c>llm_not_configured</c>, <c>llm_failed</c>, <c>quota_exceeded</c> or <c>internal</c>.</param>
/// <param name="Method"><c>structured</c> (event data embedded in the page), <c>llm</c> or <c>none</c>.</param>
/// <param name="Found">Upcoming entries on the page.</param>
/// <param name="Pending">New or changed entries that were put up for approval.</param>
/// <param name="Published">Entries written to the calendar without approval.</param>
/// <param name="Skipped">Entries that were unusable, e.g. without a valid date.</param>
/// <param name="Incomplete">The page has more entries than were read.</param>
public sealed record ImportRunResponse(
    Guid Id,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string Status,
    string? Error,
    string Method,
    int Found,
    int Pending,
    int Published,
    int Skipped,
    bool Incomplete)
{
    public static ImportRunResponse From(ImportRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new ImportRunResponse(
            run.Id,
            run.StartedAt.ToDateTimeOffset(),
            run.FinishedAt.ToDateTimeOffset(),
            run.Status switch
            {
                ImportRunStatus.Succeeded => "succeeded",
                ImportRunStatus.Unchanged => "unchanged",
                _ => "failed",
            },
            run.Error,
            run.Path switch
            {
                ImportPath.JsonLd => "structured",
                ImportPath.Llm => "llm",
                _ => "none",
            },
            run.Found,
            run.Pending,
            run.Published,
            run.Skipped,
            run.Incomplete);
    }
}

public sealed record ImportRunListResponse(IReadOnlyList<ImportRunResponse> Items);

/// <summary>A web page whose events are imported into a calendar.</summary>
/// <param name="Hints">Which entries to include or leave out, in free text.</param>
/// <param name="Approval"><c>always</c>, or <c>when_unsure</c>: sure entries are published without approval.</param>
/// <param name="Approvers">Users and groups that may approve; empty = the calendar's managers (who always may).</param>
/// <param name="PausedReason"><c>user</c>, <c>too_many_failures</c> or <c>creator_lost_access</c>; null = active.</param>
/// <param name="PendingCount">Entries waiting for approval.</param>
/// <param name="Etag">Send as <c>If-Match</c> to change or delete the source.</param>
public sealed record WebImportResponse(
    Guid Id,
    Guid CalendarId,
    string Name,
    string Url,
    int IntervalHours,
    string TimeZone,
    string? Hints,
    string Approval,
    IReadOnlyList<ImportApproverResponse> Approvers,
    string? PausedReason,
    DateTimeOffset? NextRunAt,
    ImportRunResponse? LastRun,
    int PendingCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Etag)
{
    public static WebImportResponse From(ImportSourceView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var s = view.Source;
        return new WebImportResponse(
            s.Id,
            s.CalendarId,
            s.Name,
            s.Url,
            s.IntervalHours,
            s.TimeZone,
            s.Hints,
            Format(s.Approval),
            [.. view.Approvers.Select(a => new ImportApproverResponse(
                new GrantPrincipalResponse(
                    a.Approver.PrincipalType == PrincipalType.Group ? "group" : "user",
                    a.Approver.PrincipalId,
                    a.Approver.MinRole is { } role ? GroupRoles.Format(role) : null),
                a.Name,
                a.Approver.Notify))],
            s.PausedReason,
            s.NextRunAt?.ToDateTimeOffset(),
            view.LastRun is { } run ? ImportRunResponse.From(run) : null,
            view.PendingCount,
            s.CreatedAt.ToDateTimeOffset(),
            s.UpdatedAt.ToDateTimeOffset(),
            ETagOf(s));
    }

    /// <summary>Changes with the settings, not with every run.</summary>
    public static string ETagOf(WebImportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ETags.Of(new { source.Id, source.PausedReason, UpdatedAt = source.UpdatedAt.ToDateTimeOffset() });
    }

    internal static string Format(ImportApproval approval) => approval == ImportApproval.WhenUnsure ? "when_unsure" : "always";

    internal static ImportApproval? ParseApproval(string? value) => value switch
    {
        null => null,
        "always" => ImportApproval.Always,
        "when_unsure" => ImportApproval.WhenUnsure,
        _ => throw Validation.Failed("approval", "Use always or when_unsure."),
    };
}

public sealed record WebImportListResponse(IReadOnlyList<WebImportResponse> Items);

public sealed class ImportApproverRequest
{
    /// <summary>A user or group that can read the calendar.</summary>
    [Required]
    public GrantPrincipalRequest Principal { get; init; } = new();

    /// <summary>Tell them about new entries (default: true).</summary>
    public bool Notify { get; init; } = true;

    internal ApproverInput ToInput() => new(Principal.Parse(), Notify);
}

public sealed class CreateWebImportRequest
{
    /// <summary>The public web page, e.g. <c>https://www.example.com/events</c>.</summary>
    [Required]
    [StringLength(WebImportSource.UrlMaxLength)]
    public string Url { get; init; } = string.Empty;

    /// <summary>Default: the page's host.</summary>
    [StringLength(WebImportSource.NameMaxLength)]
    public string? Name { get; init; }

    /// <summary>Hours between runs (default: a week; the plan sets the minimum).</summary>
    public int? IntervalHours { get; init; }

    /// <summary>Zone of the page's times (default: the calendar's).</summary>
    [StringLength(Calendar.TimeZoneMaxLength)]
    public string? TimeZone { get; init; }

    /// <summary>Which entries to include or leave out, e.g. "only home games".</summary>
    [StringLength(WebImportSource.HintsMaxLength)]
    public string? Hints { get; init; }

    /// <summary><c>always</c> (default) or <c>when_unsure</c>.</summary>
    public string? Approval { get; init; }

    /// <summary>Default: none, so the calendar's managers approve.</summary>
    [MaxLength(WebImportSource.MaxApprovers)]
    public IReadOnlyList<ImportApproverRequest>? Approvers { get; init; }

    /// <summary>Must be true: you may import this page.</summary>
    [Required]
    public bool TermsAccepted { get; init; }

    internal ImportSourceInput ToInput() =>
        new(Name, Url, IntervalHours, TimeZone, Hints, WebImportResponse.ParseApproval(Approval), Approvers?.Select(a => a.ToInput()).ToList());
}

/// <summary>JSON Merge Patch of a source: absent members keep their value.</summary>
public sealed class UpdateWebImportRequest
{
    [StringLength(WebImportSource.UrlMaxLength)]
    public string? Url { get; init; }

    [StringLength(WebImportSource.NameMaxLength)]
    public string? Name { get; init; }

    public int? IntervalHours { get; init; }

    [StringLength(Calendar.TimeZoneMaxLength)]
    public string? TimeZone { get; init; }

    /// <summary>Empty removes them.</summary>
    [StringLength(WebImportSource.HintsMaxLength)]
    public string? Hints { get; init; }

    /// <summary><c>always</c> or <c>when_unsure</c>.</summary>
    public string? Approval { get; init; }

    /// <summary>Replaces the whole list; empty = the calendar's managers.</summary>
    [MaxLength(WebImportSource.MaxApprovers)]
    public IReadOnlyList<ImportApproverRequest>? Approvers { get; init; }

    /// <summary><c>true</c> pauses the source, <c>false</c> resumes it (and runs it soon).</summary>
    public bool? Paused { get; init; }

    internal ImportSourceInput ToInput() =>
        new(Name, Url, IntervalHours, TimeZone, Hints, WebImportResponse.ParseApproval(Approval), Approvers?.Select(a => a.ToInput()).ToList(), Paused);
}

/// <summary>What an entry says (or an event it changes).</summary>
/// <param name="Status"><c>confirmed</c>, <c>tentative</c> or <c>cancelled</c>.</param>
public sealed record ApprovalContentResponse(
    string Title,
    EventTimeResponse Start,
    EventTimeResponse End,
    bool AllDay,
    string? Location,
    string? Description,
    string? Url,
    string Status)
{
    public static ApprovalContentResponse From(ImportedEvent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var (start, end) = EventTimeResponse.From(content.ToTimes()!);
        return new ApprovalContentResponse(content.Title, start, end, content.AllDay, content.Location, content.Description, content.Url, EventResponse.Format(content.Status));
    }
}

public sealed record ApprovalReferenceResponse(Guid Id, string Name);

/// <param name="Id">The event that looks like the same one.</param>
public sealed record ApprovalDuplicateResponse(Guid Id, string Title, EventTimeResponse Start);

/// <summary>An imported entry that waits for approval.</summary>
/// <param name="Action"><c>create</c>, <c>update</c> or <c>cancel</c> (the page no longer lists the event).</param>
/// <param name="Proposed">What is written to the calendar when the entry is accepted.</param>
/// <param name="Current">Updates and cancellations: the event as it is now.</param>
/// <param name="ChangedFields">Updates: the members that change (<c>title</c>, <c>times</c>, <c>location</c>, <c>description</c>, <c>url</c>, <c>status</c>).</param>
/// <param name="Edited">An approver changed what the page says.</param>
/// <param name="Confidence">0 to 1: how sure the import is about the entry.</param>
/// <param name="EventId">Updates and cancellations: the event.</param>
/// <param name="Etag">Send as <c>If-Match</c> to edit the entry.</param>
public sealed record ApprovalResponse(
    Guid Id,
    string Action,
    ApprovalReferenceResponse Calendar,
    ApprovalReferenceResponse Source,
    string SourceUrl,
    ApprovalContentResponse Proposed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalContentResponse? Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ChangedFields,
    bool Edited,
    double Confidence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? EventId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ApprovalDuplicateResponse? DuplicateOf,
    DateTimeOffset CreatedAt,
    string Etag)
{
    private static readonly ImportFields[] _singleFields =
        [ImportFields.Title, ImportFields.Times, ImportFields.Location, ImportFields.Description, ImportFields.Url, ImportFields.Status];

    public static ApprovalResponse From(ImportCandidateView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var c = view.Candidate;
        return new ApprovalResponse(
            c.Id,
            c.Action switch
            {
                ImportAction.Create => "create",
                ImportAction.Update => "update",
                _ => "cancel",
            },
            new ApprovalReferenceResponse(view.Calendar.Id, view.Calendar.Name),
            new ApprovalReferenceResponse(view.Source.Id, view.Source.Name),
            view.Source.Url,
            ApprovalContentResponse.From(c.Proposed),
            view.Current is null ? null : ApprovalContentResponse.From(view.Current),
            c.Action == ImportAction.Update ? [.. _singleFields.Where(f => c.Fields.HasFlag(f)).Select(Format)] : null,
            c.Proposed.DifferencesTo(c.Original) != ImportFields.None,
            c.Confidence,
            c.EventId,
            view.DuplicateOf is { } duplicate ? new ApprovalDuplicateResponse(duplicate.Id, duplicate.Title, EventTimeResponse.From(duplicate.Times).Start) : null,
            c.CreatedAt.ToDateTimeOffset(),
            ETagOf(c));
    }

    public static string ETagOf(ImportCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return ETags.Of(new { candidate.Id, candidate.State, candidate.Action, candidate.Proposed, UpdatedAt = candidate.UpdatedAt.ToDateTimeOffset() });
    }

    private static string Format(ImportFields field) => field switch
    {
        ImportFields.Title => "title",
        ImportFields.Times => "times",
        ImportFields.Location => "location",
        ImportFields.Description => "description",
        ImportFields.Url => "url",
        _ => "status",
    };
}

public sealed record ApprovalListResponse(IReadOnlyList<ApprovalResponse> Items, string? NextCursor);

public sealed record ApprovalCountResponse(int Count);

/// <summary>Changes what is written when the entry is accepted; absent members keep their value.</summary>
public sealed class UpdateApprovalRequest
{
    [StringLength(Event.TitleMaxLength)]
    public string? Title { get; init; }

    public EventTimeRequest? Start { get; init; }

    /// <summary>All-day end dates are exclusive.</summary>
    public EventTimeRequest? End { get; init; }

    /// <summary>Empty removes it.</summary>
    [StringLength(Event.LocationMaxLength)]
    public string? Location { get; init; }

    /// <summary>Empty removes it.</summary>
    [StringLength(Event.DescriptionMaxLength)]
    public string? Description { get; init; }

    /// <summary>Empty removes it.</summary>
    [StringLength(Event.UrlMaxLength)]
    public string? Url { get; init; }

    internal EventDetails ToDetails() => new(Title, Description, Location, Url);
}

public sealed class DecideApprovalsRequest
{
    /// <summary>1 to 200 entries.</summary>
    [Required]
    [MinLength(1)]
    [MaxLength(ImportReviewService.MaxDecisions)]
    public IReadOnlyList<Guid> Ids { get; init; } = [];

    /// <summary><c>accept</c> (write to the calendar) or <c>reject</c>.</summary>
    [Required]
    public string Decision { get; init; } = string.Empty;

    internal bool Accept() => Decision switch
    {
        "accept" => true,
        "reject" => false,
        _ => throw Validation.Failed("decision", "Use accept or reject."),
    };
}

/// <param name="Error">Why this entry was not decided (a problem code such as <c>not_found</c>); null = decided.</param>
public sealed record ApprovalDecisionResponse(Guid Id, string? Error);

public sealed record ApprovalDecisionsResponse(IReadOnlyList<ApprovalDecisionResponse> Results);
