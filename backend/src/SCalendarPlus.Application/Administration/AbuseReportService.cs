using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Bookings;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Application.Users;
using SCalendarPlus.Core.Administration;
using SCalendarPlus.Core.Bookings;

namespace SCalendarPlus.Application.Administration;

/// <summary>A report with what an admin needs to judge it. <paramref name="Creator"/> is null for deleted accounts.</summary>
/// <param name="LinkActive">The share link or booking page still works.</param>
/// <param name="BookingPage">Null when the report is about a share link.</param>
public sealed record AbuseReportView(
    AbuseReport Report,
    Guid CalendarId,
    string CalendarName,
    string? LinkLabel,
    bool LinkActive,
    Guid CreatorId,
    UserSummary? Creator,
    BookingPage? BookingPage = null);

/// <summary>Reports about public share links and booking pages: anybody who has the link can send one, admins resolve them.</summary>
public sealed partial class AbuseReportService(
    IAppDbContext db,
    IUserDirectory users,
    AclVersions versions,
    IAuditLog audit,
    IEmailOutbox outbox,
    IOptions<AbuseOptions> options,
    IOptions<AppOptions> app,
    IOptions<BrandOptions> brand,
    IClock clock)
{
    /// <summary>More open reports about one link or page add nothing; further ones are accepted and dropped.</summary>
    public const int MaxOpenPerTarget = 20;

    private const string ReportsPath = "/admin/reports";

    /// <param name="url">The feed address of the link (<c>https</c> or <c>webcal</c>), or of the page that embeds it (<c>/embed/calendar#{secret}</c>); or of a booking page.</param>
    /// <exception cref="AppException"><c>not_found</c>: no active link or page has this address.</exception>
    public async Task CreateAsync(string url, AbuseReason reason, string? details, string? email, CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var linkId = await ActiveLinkAsync(url ?? string.Empty, now, cancellationToken).ConfigureAwait(false);
        var pageId = linkId is null ? await ActivePageAsync(url ?? string.Empty, cancellationToken).ConfigureAwait(false) : null;
        var target = linkId ?? pageId ?? throw new AppException(ErrorCodes.NotFound, "There is no active share link or booking page with this address.");

        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(target, ct).ConfigureAwait(false);
            var open = await OpenAbout(target).CountAsync(ct).ConfigureAwait(false);
            if (open >= MaxOpenPerTarget)
            {
                return 0;
            }

            // One email per link or page until its reports are resolved: a flood of reports must not flood the mailbox.
            if (open == 0 && options.Value.NotifyEmail?.Trim() is { Length: > 0 } recipient)
            {
                outbox.Queue(Notification(recipient, bookingPage: pageId is not null));
            }

            db.AbuseReports.Add(new AbuseReport
            {
                Id = Guid.CreateVersion7(),
                ShareLinkId = linkId,
                BookingPageId = pageId,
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
    /// Closes a report. <see cref="AbuseResolution.TakenDown"/> revokes the link, or switches the booking page off so
    /// that its managers can't switch it on again, and closes every other open report about it too. Details and email address of the closed reports are deleted.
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
            throw Validation.Failed("note", "Say why it is taken down.");
        }

        return await db.InTransactionAsync(async ct =>
        {
            var target = await db.AbuseReports.Where(r => r.Id == id).Select(r => r.ShareLinkId ?? r.BookingPageId).SingleOrDefaultAsync(ct).ConfigureAwait(false)
                ?? throw new AppException(ErrorCodes.NotFound, "Report not found.");
            await db.LockAsync(target, ct).ConfigureAwait(false);
            var report = await db.AbuseReports.SingleAsync(r => r.Id == id, ct).ConfigureAwait(false);
            if (report.ResolvedAt is not null)
            {
                throw new AppException(ErrorCodes.Conflict, "The report is already resolved.");
            }

            var now = clock.Now();
            List<AbuseReport> closing = [report];
            if (resolution == AbuseResolution.TakenDown)
            {
                closing = await OpenAbout(target).ToListAsync(ct).ConfigureAwait(false);
                if (report.BookingPageId is { } pageId)
                {
                    await TakePageDownAsync(pageId, id, cleaned, now, ct).ConfigureAwait(false);
                }
                else
                {
                    await RevokeLinkAsync(target, id, cleaned, now, ct).ConfigureAwait(false);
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

    private async Task<Guid?> ActiveLinkAsync(string url, Instant now, CancellationToken cancellationToken)
    {
        var token = LinkPattern().Match(url).Groups["token"].Value;
        if (!SecretTokens.IsWellFormed(token))
        {
            return null;
        }

        var hash = SecretTokens.Hash(token);
        var link = await db.ShareLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == hash, cancellationToken).ConfigureAwait(false);
        return link is not null && link.IsActive(now) ? link.Id : null;
    }

    private async Task<Guid?> ActivePageAsync(string url, CancellationToken cancellationToken)
    {
        var slug = PagePattern().Match(url).Groups["slug"].Value;
        return BookingPage.IsValidSlug(slug)
            ? await db.BookingPages.Where(p => p.Slug == slug && p.Active && p.TakenDownAt == null).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <param name="target">Id of a share link or booking page.</param>
    private IQueryable<AbuseReport> OpenAbout(Guid target) =>
        db.AbuseReports.Where(r => (r.ShareLinkId == target || r.BookingPageId == target) && r.ResolvedAt == null);

    private async Task RevokeLinkAsync(Guid linkId, Guid reportId, string? note, Instant now, CancellationToken cancellationToken)
    {
        var link = await db.ShareLinks.SingleAsync(l => l.Id == linkId, cancellationToken).ConfigureAwait(false);
        if (link.RevokedAt is not null)
        {
            return;
        }

        link.RevokedAt = now;
        await versions.BumpCalendarAsync(link.CalendarId, cancellationToken).ConfigureAwait(false);
        audit.Record(
            ShareLinkAuditActions.TakenDown,
            CalendarAuditActions.ResourceType,
            link.CalendarId.ToString(),
            new { ShareLinkId = link.Id, link.Label },
            new { ReportId = reportId, Note = note });
    }

    private async Task TakePageDownAsync(Guid pageId, Guid reportId, string? note, Instant now, CancellationToken cancellationToken)
    {
        // Not through the row version: a manager who keeps saving the page must not hold up its takedown.
        var changed = await db.BookingPages.Where(p => p.Id == pageId && p.TakenDownAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.TakenDownAt, now), cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            return;
        }

        var page = await db.BookingPages.AsNoTracking().SingleAsync(p => p.Id == pageId, cancellationToken).ConfigureAwait(false);
        var calendar = await db.Calendars.AsNoTracking().SingleAsync(c => c.Id == page.CalendarId, cancellationToken).ConfigureAwait(false);
        audit.Record(
            BookingAuditActions.PageTakenDown,
            BookingAuditActions.PageResourceType,
            pageId.ToString(),
            new { page.CalendarId, page.Slug, page.Title },
            new { ReportId = reportId, Note = note },
            await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false));
    }

    private async Task<List<AbuseReportView>> ViewsAsync(IReadOnlyList<AbuseReport> reports, CancellationToken cancellationToken)
    {
        var now = clock.Now();
        var linkIds = reports.Select(r => r.ShareLinkId).OfType<Guid>().Distinct().ToList();
        var links = await db.ShareLinks.AsNoTracking().Where(l => linkIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken).ConfigureAwait(false);
        var pageIds = reports.Select(r => r.BookingPageId).OfType<Guid>().Distinct().ToList();
        var pages = await db.BookingPages.AsNoTracking().Where(p => pageIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken).ConfigureAwait(false);
        var calendarIds = links.Values.Select(l => l.CalendarId).Concat(pages.Values.Select(p => p.CalendarId)).Distinct().ToList();
        var names = await db.Calendars.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken).ConfigureAwait(false);
        var creators = await users.GetAsync([.. links.Values.Select(l => l.CreatedBy).Concat(pages.Values.Select(p => p.CreatedBy)).Distinct()], cancellationToken).ConfigureAwait(false);
        return [.. reports.Select(r =>
        {
            if (r.BookingPageId is { } pageId)
            {
                var page = pages[pageId];
                return new AbuseReportView(r, page.CalendarId, names[page.CalendarId], null, page is { Active: true, TakenDownAt: null }, page.CreatedBy, creators.GetValueOrDefault(page.CreatedBy), page);
            }

            var link = links[r.ShareLinkId!.Value];
            return new AbuseReportView(r, link.CalendarId, names[link.CalendarId], link.Label, link.IsActive(now), link.CreatedBy, creators.GetValueOrDefault(link.CreatedBy));
        })];
    }

    /// <summary>Says only that there is something to look at: reports hold personal data, mailboxes keep it forever.</summary>
    private EmailMessage Notification(string recipient, bool bookingPage) =>
        new EmailTemplate(
            brand.Value,
            bookingPage ? "A booking page was reported" : "A shared calendar was reported",
            [$"Somebody reported a {(bookingPage ? "booking page" : "publicly shared calendar")}. Open the admin console to see the report."],
            new EmailAction("Open reports", new Uri(app.Value.PublicBaseUrl.TrimEnd('/') + ReportsPath))).Render(recipient);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^\s*(?:https?|webcals?)://[^/\s]+/(?:ical/v1/s/(?<token>[^/\s?#]+)\.ics|embed/calendar/?(?:\?[^\s#]*)?#(?<token>[^/\s?#&]+))\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^\s*https?://[^/\s]+/(?:embed/)?book/(?<slug>[^/\s?#]+)/?(?:[?#]\S*)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PagePattern();
}
