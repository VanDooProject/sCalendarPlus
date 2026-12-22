using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Administration;

namespace SCalenderPlus.Application.Administration;

/// <summary>A report with what an admin needs to judge it. <paramref name="Creator"/> is null for deleted accounts.</summary>
public sealed record AbuseReportView(
    AbuseReport Report,
    Guid CalendarId,
    string CalendarName,
    string? LinkLabel,
    bool LinkActive,
    Guid CreatorId,
    UserSummary? Creator);

/// <summary>Reports about public share links: anybody who has the link can send one, admins resolve them.</summary>
public sealed partial class AbuseReportService(
    IAppDbContext db,
    IUserDirectory users,
    AclVersions versions,
    IAuditLog audit,
    IClock clock)
{
    /// <summary>More open reports about one link add nothing; further ones are accepted and dropped.</summary>
    public const int MaxOpenPerLink = 20;

    /// <param name="url">The feed address of the link (<c>https</c> or <c>webcal</c>).</param>
    /// <exception cref="AppException"><c>not_found</c>: no active link has this address.</exception>
    public async Task CreateAsync(string url, AbuseReason reason, string? details, string? email, CancellationToken cancellationToken = default)
    {
        var token = LinkPattern().Match(url ?? string.Empty).Groups["token"].Value;
        var now = clock.Now();
        var hash = SecretTokens.IsWellFormed(token) ? SecretTokens.Hash(token) : null;
        var link = hash is null ? null : await db.ShareLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == hash, cancellationToken).ConfigureAwait(false);
        if (link is null || !link.IsActive(now))
        {
            throw new AppException(ErrorCodes.NotFound, "There is no active share link with this address.");
        }

        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(link.Id, ct).ConfigureAwait(false);
            if (await db.AbuseReports.CountAsync(r => r.ShareLinkId == link.Id && r.ResolvedAt == null, ct).ConfigureAwait(false) >= MaxOpenPerLink)
            {
                return 0;
            }

            db.AbuseReports.Add(new AbuseReport
            {
                Id = Guid.CreateVersion7(),
                ShareLinkId = link.Id,
                Reason = reason,
                Details = Clean(details),
                ReporterEmail = Clean(email),
                CreatedAt = now,
            });
            return await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Open reports oldest first, or resolved ones newest first.</summary>
    public async Task<Page<AbuseReportView>> ListAsync(bool resolved, PageRequest page, CancellationToken cancellationToken = default)
    {
        var query = db.AbuseReports.AsNoTracking().Where(r => r.ResolvedAt != null == resolved);
        if (page.After is { } after)
        {
            query = resolved ? query.Where(r => r.Id < after) : query.Where(r => r.Id > after);
        }

        var reports = await (resolved ? query.OrderByDescending(r => r.Id) : query.OrderBy(r => r.Id))
            .Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return page.ToPage(await ViewsAsync(reports, cancellationToken).ConfigureAwait(false), v => v.Report.Id);
    }

    /// <summary>
    /// Closes a report. <see cref="AbuseResolution.TakenDown"/> revokes the link and closes every other open report
    /// about it too. Details and email address of the closed reports are deleted.
    /// </summary>
    public async Task<AbuseReportView> ResolveAsync(Guid adminId, Guid id, AbuseResolution resolution, string? note, CancellationToken cancellationToken = default)
    {
        var cleaned = Clean(note);
        if (cleaned is { Length: > AbuseReport.NoteMaxLength })
        {
            throw Validation.Failed("note", $"Use at most {AbuseReport.NoteMaxLength} characters.");
        }

        if (resolution == AbuseResolution.TakenDown && cleaned is null)
        {
            throw Validation.Failed("note", "Say why the link is taken down.");
        }

        return await db.InTransactionAsync(async ct =>
        {
            var linkId = await db.AbuseReports.Where(r => r.Id == id).Select(r => (Guid?)r.ShareLinkId).SingleOrDefaultAsync(ct).ConfigureAwait(false)
                ?? throw new AppException(ErrorCodes.NotFound, "Report not found.");
            await db.LockAsync(linkId, ct).ConfigureAwait(false);
            var report = await db.AbuseReports.SingleAsync(r => r.Id == id, ct).ConfigureAwait(false);
            if (report.ResolvedAt is not null)
            {
                throw new AppException(ErrorCodes.Conflict, "The report is already resolved.");
            }

            var now = clock.Now();
            List<AbuseReport> closing = [report];
            if (resolution == AbuseResolution.TakenDown)
            {
                closing = await db.AbuseReports.Where(r => r.ShareLinkId == linkId && r.ResolvedAt == null).ToListAsync(ct).ConfigureAwait(false);
                var link = await db.ShareLinks.SingleAsync(l => l.Id == linkId, ct).ConfigureAwait(false);
                if (link.RevokedAt is null)
                {
                    link.RevokedAt = now;
                    await versions.BumpCalendarAsync(link.CalendarId, ct).ConfigureAwait(false);
                    audit.Record(
                        ShareLinkAuditActions.TakenDown,
                        CalendarAuditActions.ResourceType,
                        link.CalendarId.ToString(),
                        new { ShareLinkId = link.Id, link.Label },
                        new { ReportId = id, Note = cleaned });
                }
            }

            foreach (var item in closing)
            {
                item.ResolvedAt = now;
                item.ResolvedBy = adminId;
                item.Resolution = resolution;
                item.Note = cleaned;
                item.Details = null;
                item.ReporterEmail = null;
                audit.Record("abuse_report.resolved", "abuse_report", item.Id.ToString(), null, new { Resolution = resolution.ToString(), Note = cleaned });
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return (await ViewsAsync([report], ct).ConfigureAwait(false))[0];
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<AbuseReportView>> ViewsAsync(IReadOnlyList<AbuseReport> reports, CancellationToken cancellationToken)
    {
        var now = clock.Now();
        var ids = reports.Select(r => r.ShareLinkId).Distinct().ToList();
        var links = await db.ShareLinks.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var calendarIds = links.Values.Select(l => l.CalendarId).Distinct().ToList();
        var names = await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken).ConfigureAwait(false);
        var creators = await users.GetAsync([.. links.Values.Select(l => l.CreatedBy)], cancellationToken).ConfigureAwait(false);
        return [.. reports.Select(r =>
        {
            var link = links[r.ShareLinkId];
            return new AbuseReportView(r, link.CalendarId, names[link.CalendarId], link.Label, link.IsActive(now), link.CreatedBy, creators.GetValueOrDefault(link.CreatedBy));
        })];
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^\s*(?:https?|webcals?)://[^/\s]+/ical/v1/s/(?<token>[^/\s?#]+)\.ics\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex LinkPattern();
}
