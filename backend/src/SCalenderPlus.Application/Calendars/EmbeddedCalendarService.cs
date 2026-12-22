using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Calendars;

/// <summary>What the widget shows around the events.</summary>
/// <param name="PoweredBy">Free plan of the calendar's subject: the widget names the product (plans.md).</param>
public sealed record EmbeddedCalendar(Calendar Calendar, CalendarLevel Level, bool PoweredBy);

/// <summary>
/// The calendar widget on other websites (api.md "Embedded calendars"): anonymous reads through a share link made
/// for a website (<see cref="ShareLink.Embed"/>). The link is looked up on every request, so a revoked one stops at
/// once; unknown, malformed, revoked and expired links and links not made for a website all answer 404. Events come
/// from <see cref="EventQueryService.ShareLinkWindowAsync"/> with the link's level as ceiling.
/// </summary>
public sealed class EmbeddedCalendarService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    EventQueryService events,
    IEntitlementService entitlements,
    IEmailOutbox emails,
    IOptions<AbuseOptions> abuse,
    IClock clock)
{
    public async Task<EmbeddedCalendar> GetAsync(string? token, CancellationToken cancellationToken = default)
    {
        var (link, calendar, _) = await OpenAsync(token, cancellationToken).ConfigureAwait(false);
        var subject = await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var plan = (await entitlements.GetAsync(subject, cancellationToken).ConfigureAwait(false)).Plan;
        return new EmbeddedCalendar(calendar, link.Level, plan == Plan.Free);
    }

    public async Task<EventWindow> WindowAsync(string? token, EventWindowQuery query, CancellationToken cancellationToken = default)
    {
        var (link, calendar, acl) = await OpenAsync(token, cancellationToken).ConfigureAwait(false);
        var now = clock.Now();
        if (link.LastUsedAt is null || now - link.LastUsedAt.Value >= FeedService.LastUsedResolution)
        {
            await db.ShareLinks.Where(l => l.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        }

        return await events.ShareLinkWindowAsync(link.Level, calendar, acl, query, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stores a visitor's report and emails the operator (<see cref="AbuseOptions.NotifyEmail"/>).</summary>
    public async Task ReportAsync(string? token, AbuseReason reason, string? message, string? contactEmail, CancellationToken cancellationToken = default)
    {
        var (link, calendar, _) = await OpenAsync(token, cancellationToken).ConfigureAwait(false);
        var report = new AbuseReport
        {
            Id = Guid.CreateVersion7(),
            ShareLinkId = link.Id,
            CalendarId = calendar.Id,
            Reason = reason,
            Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(),
            ContactEmail = string.IsNullOrWhiteSpace(contactEmail) ? null : contactEmail.Trim(),
            CreatedAt = clock.Now(),
        };
        db.AbuseReports.Add(report);
        if (!string.IsNullOrWhiteSpace(abuse.Value.NotifyEmail))
        {
            emails.Queue(new EmailTemplate(
                $"Abuse report: {reason}",
                [
                    $"A visitor reported an embedded calendar ({reason}).",
                    $"Report {report.Id}, share link {link.Id}, calendar {calendar.Id} (\"{calendar.Name}\").",
                    $"Message: {report.Message ?? "-"}",
                    $"Contact: {report.ContactEmail ?? "-"}",
                    "How to take the calendar off the web: docs/deployment/coolify.md, \"Abuse reports\".",
                ]).Render(abuse.Value.NotifyEmail));
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(ShareLink Link, Calendar Calendar, CalendarAcl Acl)> OpenAsync(string? token, CancellationToken cancellationToken)
    {
        if (token is not null && SecretTokens.IsWellFormed(token))
        {
            var hash = SecretTokens.Hash(token);
            var link = await db.ShareLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == hash && l.Embed, cancellationToken).ConfigureAwait(false);
            if (link is not null && link.IsActive(clock.Now())
                && await calendars.FindAclAsync(link.CalendarId, cancellationToken).ConfigureAwait(false) is { } found)
            {
                return (link, found.Calendar, found.Acl);
            }
        }

        throw new AppException(ErrorCodes.NotFound, "This calendar is not available.");
    }
}
