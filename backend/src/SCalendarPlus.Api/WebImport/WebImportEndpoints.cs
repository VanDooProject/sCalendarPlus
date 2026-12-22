using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.WebImport;

namespace SCalendarPlus.Api.WebImport;

/// <summary>
/// Import of events from web pages (docs/architecture/llm-import.md): <c>/calendars/{id}/web-imports</c> and
/// <c>/web-imports/{id}</c> for calendar managers, <c>/approvals</c> for whoever may approve the imported entries.
/// </summary>
internal static class WebImportEndpoints
{
    private const string SourceETag = "GET /api/v1/calendars/{id}/web-imports";
    private const string ApprovalETag = "GET /api/v1/approvals";

    public static RouteGroupBuilder MapWebImportEndpoints(this RouteGroupBuilder api)
    {
        var calendars = api.MapGroup("/calendars/{id:guid}/web-imports").WithTags("Web imports");
        calendars.MapGet("/", ListAsync).WithName("ListWebImports")
            .WithSummary("The web pages imported into a calendar (manage)")
            .WithDescription("Ordered by creation. Below manage: 403; no level: 404.");
        calendars.MapPost("/", CreateAsync).WithName("CreateWebImport").RequireVerifiedEmail()
            .WithSummary("Import events from a web page (manage)")
            .WithDescription("Runs right away and then at the interval. Found entries wait at GET /approvals. Approvers must be able to read the calendar (else 400). Over the plan's number of imports: 402 plan_limit_reached; interval or approval mode not in the plan: 402 as well. Frozen calendars: 409 calendar_frozen.");

        var sources = api.MapGroup("/web-imports/{id:guid}").WithTags("Web imports");
        sources.MapPatch("/", UpdateAsync).WithName("UpdateWebImport")
            .Accepts<UpdateWebImportRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Change, pause or resume an import (manage; requires If-Match)");
        sources.MapDelete("/", DeleteAsync).WithName("DeleteWebImport")
            .WithSummary("Delete an import with its waiting entries (manage; requires If-Match)")
            .WithDescription("Events that were already imported stay in the calendar.");
        sources.MapPost("/run", RunAsync).WithName("RunWebImport")
            .WithSummary("Run an import now (manage)")
            .WithDescription("At most once per minute: a second call is the same run. Paused imports: 409.");
        sources.MapGet("/runs", RunsAsync).WithName("ListWebImportRuns")
            .WithSummary("The last 20 runs of an import, newest first (manage)");

        var approvals = api.MapGroup("/approvals").WithTags("Approvals");
        approvals.MapGet("/", ListApprovalsAsync).WithName("ListApprovals")
            .WithSummary("Imported entries that wait for my approval (cursor-paginated)")
            .WithDescription("Entries of all calendars I manage and of imports that name me or one of my groups as approver. sourceId: only of this import.");
        approvals.MapGet("/count", CountApprovalsAsync).WithName("CountApprovals")
            .WithSummary("How many entries wait for my approval");
        approvals.MapPatch("/{id:guid}", UpdateApprovalAsync).WithName("UpdateApproval")
            .Accepts<UpdateApprovalRequest>(MeEndpoints.MergePatchJson, "application/json")
            .WithSummary("Correct an entry before accepting it (approvers; requires If-Match)")
            .WithDescription("Not an approver: 404. Already decided: 409.");
        approvals.MapPost("/decisions", DecideAsync).WithName("DecideApprovals")
            .WithSummary("Accept or reject entries (approvers)")
            .WithDescription("Each entry is decided on its own; one that cannot be decided (any more) has an error in the result and does not hold up the others.");

        return api;
    }

    private static async Task<Ok<WebImportListResponse>> ListAsync(Guid id, ClaimsPrincipal principal, ImportSourceService sources, CancellationToken cancellationToken)
    {
        var views = await sources.ListAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new WebImportListResponse([.. views.Select(WebImportResponse.From)]));
    }

    private static async Task<Created<WebImportResponse>> CreateAsync(
        Guid id,
        CreateWebImportRequest request,
        ClaimsPrincipal principal,
        ImportSourceService sources,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var source = WebImportResponse.From(await sources.CreateAsync(principal.UserId(), id, request.ToInput(), request.TermsAccepted, cancellationToken).ConfigureAwait(false));
        response.Headers.ETag = source.Etag;
        return TypedResults.Created($"{ApiV1.BasePath}/web-imports/{source.Id}", source);
    }

    private static async Task<Ok<WebImportResponse>> UpdateAsync(
        Guid id,
        [FromBody] UpdateWebImportRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        ImportSourceService sources,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await sources.UpdateAsync(
            principal.UserId(),
            id,
            request.ToInput(),
            current => ETags.Require(ifMatch, WebImportResponse.ETagOf(current), SourceETag),
            cancellationToken).ConfigureAwait(false);
        var source = WebImportResponse.From(view);
        response.Headers.ETag = source.Etag;
        return TypedResults.Ok(source);
    }

    private static async Task<NoContent> DeleteAsync(
        Guid id,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        ImportSourceService sources,
        CancellationToken cancellationToken)
    {
        await sources.DeleteAsync(principal.UserId(), id, current => ETags.Require(ifMatch, WebImportResponse.ETagOf(current), SourceETag), cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Accepted> RunAsync(Guid id, ClaimsPrincipal principal, ImportSourceService sources, CancellationToken cancellationToken)
    {
        await sources.RunNowAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Ok<ImportRunListResponse>> RunsAsync(Guid id, ClaimsPrincipal principal, ImportSourceService sources, CancellationToken cancellationToken)
    {
        var runs = await sources.RunsAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ImportRunListResponse([.. runs.Select(ImportRunResponse.From)]));
    }

    private static async Task<Ok<ApprovalListResponse>> ListApprovalsAsync(
        [FromQuery] Guid? sourceId,
        [FromQuery] int? limit,
        [FromQuery] string? cursor,
        ClaimsPrincipal principal,
        ImportReviewService reviews,
        CancellationToken cancellationToken)
    {
        var page = await reviews.ListAsync(principal.UserId(), sourceId, PageRequest.Parse(limit, cursor), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ApprovalListResponse([.. page.Items.Select(ApprovalResponse.From)], page.NextCursor));
    }

    private static async Task<Ok<ApprovalCountResponse>> CountApprovalsAsync(ClaimsPrincipal principal, ImportReviewService reviews, CancellationToken cancellationToken) =>
        TypedResults.Ok(new ApprovalCountResponse(await reviews.CountAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<ApprovalResponse>> UpdateApprovalAsync(
        Guid id,
        [FromBody] UpdateApprovalRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        ImportReviewService reviews,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await reviews.EditAsync(
            principal.UserId(),
            id,
            request.ToDetails(),
            request.Start?.ToInput(),
            request.End?.ToInput(),
            current => ETags.Require(ifMatch, ApprovalResponse.ETagOf(current.Candidate), ApprovalETag),
            cancellationToken).ConfigureAwait(false);
        var approval = ApprovalResponse.From(view);
        response.Headers.ETag = approval.Etag;
        return TypedResults.Ok(approval);
    }

    private static async Task<Ok<ApprovalDecisionsResponse>> DecideAsync(DecideApprovalsRequest request, ClaimsPrincipal principal, ImportReviewService reviews, CancellationToken cancellationToken)
    {
        var results = await reviews.DecideAsync(principal.UserId(), request.Ids, request.Accept(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new ApprovalDecisionsResponse([.. results.Select(r => new ApprovalDecisionResponse(r.Id, r.Error))]));
    }
}
