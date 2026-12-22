using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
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
/// once; unknown, malformed, revoked and expired links, links not made for a website and those of suspended accounts all answer 404. Events come
/// from <see cref="EventQueryService.ShareLinkWindowAsync"/> with the link's level as ceiling.
/// </summary>
public sealed class EmbeddedCalendarService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    EventQueryService events,
    IEntitlementService entitlements,
    IUserDirectory users,
    IClock clock)
{
    public async Task<EmbeddedCalendar> GetAsync(string? token, CancellationToken cancellationToken = default)
    {
        var (link, calendar, _) = await OpenAsync(token, cancellationToken).ConfigureAwait(false);
        var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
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

    private async Task<(ShareLink Link, Calendar Calendar, CalendarAcl Acl)> OpenAsync(string? token, CancellationToken cancellationToken)
    {
        if (token is not null && SecretTokens.IsWellFormed(token))
        {
            var hash = SecretTokens.Hash(token);
            var link = await db.ShareLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == hash && l.Embed, cancellationToken).ConfigureAwait(false);
            if (link is not null && link.IsActive(clock.Now())
                && await calendars.FindAclAsync(link.CalendarId, cancellationToken).ConfigureAwait(false) is { } found
                && !await users.AnySuspendedAsync(found.Calendar.OwnerUserId is { } owner ? [link.CreatedBy, owner] : [link.CreatedBy], cancellationToken).ConfigureAwait(false))
            {
                return (link, found.Calendar, found.Acl);
            }
        }

        throw new AppException(ErrorCodes.NotFound, "This calendar is not available.");
    }
}
