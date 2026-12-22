using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using NodaTime;
using SCalendarPlus.Application.Accounts;

namespace SCalendarPlus.Api.Auth;

/// <summary>The caller's personal data export.</summary>
/// <param name="Status"><c>none</c> (never requested, or expired), <c>pending</c>, <c>ready</c> or <c>failed</c>.</param>
/// <param name="ExpiresAt">Until when it can be downloaded (<c>ready</c> only).</param>
/// <param name="Size">Bytes of the zip (<c>ready</c> only).</param>
public sealed record DataExportResponse(string Status, DateTimeOffset? RequestedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ExpiresAt, long? Size)
{
    internal static DataExportResponse From(DataExportState? export) =>
        export is null
            ? new("none", null, null, null, null)
            : new(
                export.Status.ToString().ToLowerInvariant(),
                export.RequestedAt.ToDateTimeOffset(),
                export.CompletedAt?.ToDateTimeOffset(),
                export.ExpiresAt?.ToDateTimeOffset(),
                export.Size);
}

/// <summary><c>/api/v1/me/export</c>: the personal data export (GDPR), built by the worker.</summary>
internal static class DataExportEndpoints
{
    public static RouteGroupBuilder MapDataExportEndpoints(this RouteGroupBuilder me)
    {
        me.MapGet("/export", GetAsync).WithName("GetDataExport")
            .WithSummary("State of my personal data export");
        me.MapPost("/export", RequestAsync).WithName("RequestDataExport")
            .WithSummary("Request a personal data export (built in the background)")
            .WithDescription("Replaces a finished export; while one is pending, answers with that one. The zip holds data.json and one .ics file per calendar and can be downloaded for 7 days.");
        me.MapGet("/export/download", DownloadAsync).WithName("DownloadDataExport")
            .WithSummary("Download my finished export (zip)")
            .WithDescription("404 unless the export is ready and not expired.")
            .Produces(StatusCodes.Status200OK, contentType: "application/zip");
        return me;
    }

    private static async Task<Ok<DataExportResponse>> GetAsync(ClaimsPrincipal principal, DataExportService exports, CancellationToken cancellationToken) =>
        TypedResults.Ok(DataExportResponse.From(await exports.FindAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)));

    private static async Task<Accepted<DataExportResponse>> RequestAsync(ClaimsPrincipal principal, DataExportService exports, CancellationToken cancellationToken) =>
        TypedResults.Accepted((string?)null, DataExportResponse.From(await exports.RequestAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)));

    private static async Task<IResult> DownloadAsync(ClaimsPrincipal principal, DataExportService exports, HttpResponse response, CancellationToken cancellationToken)
    {
        var (content, completedAt) = await exports.DownloadAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return Results.File(content, "application/zip", $"scalendarplus-export-{completedAt.InUtc().Date:uuuu-MM-dd}.zip");
    }
}
