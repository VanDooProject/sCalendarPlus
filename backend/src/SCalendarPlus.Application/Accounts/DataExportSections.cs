using Microsoft.EntityFrameworkCore;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Billing;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Core.Groups;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Core.Organizations;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Accounts;

/// <summary><c>groups</c>: the user's memberships (other members are not the user's data).</summary>
internal sealed class GroupsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "groups";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == user.UserId)
            .Join(db.Groups, m => m.GroupId, g => g.Id, (m, g) => new { g.Id, g.Name, g.Description, m.Role, m.JoinedAt, g.OwnerUserId })
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(m => new
        {
            m.Id,
            m.Name,
            m.Description,
            Role = GroupRoles.Format(m.Role),
            BillingOwner = m.OwnerUserId == user.UserId,
            JoinedAt = m.JoinedAt.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>groupInvites</c>: invites the user created, with the addresses they entered; never the tokens.</summary>
internal sealed class InvitesExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "groupInvites";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.GroupInvites.AsNoTracking().Where(i => i.CreatedBy == user.UserId)
            .OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(i => new
        {
            i.Id,
            i.GroupId,
            i.Email,
            Role = GroupRoles.Format(i.Role),
            i.Uses,
            i.MaxUses,
            CreatedAt = i.CreatedAt.ToDateTimeOffset(),
            ExpiresAt = i.ExpiresAt.ToDateTimeOffset(),
            RevokedAt = i.RevokedAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>calendars</c>: every calendar the user sees with their level and overlay; its sharing only for managers.</summary>
internal sealed class CalendarsExportSection(IAppDbContext db, CalendarAccessLoader access) : IDataExportSection
{
    public string Name => "calendars";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var visible = await access.VisibleAsync(user, cancellationToken: cancellationToken).ConfigureAwait(false);
        var prefs = await db.CalendarPrefs.AsNoTracking().Where(p => p.UserId == user.UserId)
            .ToDictionaryAsync(p => p.CalendarId, cancellationToken).ConfigureAwait(false);
        return visible.Select(v =>
        {
            var (calendar, acl, level) = v;
            var manages = level >= CalendarLevel.Manage;
            var overlay = prefs.GetValueOrDefault(calendar.Id);
            return new
            {
                calendar.Id,
                calendar.Name,
                calendar.Description,
                calendar.Color,
                calendar.DefaultTimeZone,
                Owner = calendar.Owner.Type == PrincipalType.Group ? "group" : calendar.OwnerUserId == user.UserId ? "me" : "user",
                calendar.OwnerGroupId,
                MyLevel = PermissionLevels.Format(level),
                SharedWith = manages ? acl.Grants.Select(g => new { Principal = g.Principal.ToString(), Level = PermissionLevels.Format(g.Level) }) : null,
                MyColor = overlay?.Color,
                Hidden = overlay?.Hidden,
                CreatedAt = calendar.CreatedAt.ToDateTimeOffset(),
            };
        });
    }
}

/// <summary><c>feedLinks</c> and <c>shareLinks</c>: the links the user created, never their secrets.</summary>
internal sealed class FeedLinksExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "feedLinks";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.FeedTokens.AsNoTracking().Where(t => t.UserId == user.UserId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(t => new
        {
            t.Id,
            t.Name,
            Scope = t.Scope.ToString(),
            t.CalendarId,
            t.IncludePastDays,
            CreatedAt = t.CreatedAt.ToDateTimeOffset(),
            LastUsedAt = t.LastUsedAt?.ToDateTimeOffset(),
            RevokedAt = t.RevokedAt?.ToDateTimeOffset(),
        });
    }
}

/// <inheritdoc cref="FeedLinksExportSection"/>
internal sealed class ShareLinksExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "shareLinks";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.ShareLinks.AsNoTracking().Where(l => l.CreatedBy == user.UserId)
            .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(l => new
        {
            l.Id,
            l.CalendarId,
            l.Label,
            Level = PermissionLevels.Format(l.Level),
            l.Embed,
            CreatedAt = l.CreatedAt.ToDateTimeOffset(),
            ExpiresAt = l.ExpiresAt?.ToDateTimeOffset(),
            RevokedAt = l.RevokedAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>telegram</c>: the linked chat and the notification settings, never the pending link code; null = never used.</summary>
internal sealed class TelegramExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "telegram";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var link = await db.TelegramLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == user.UserId, cancellationToken).ConfigureAwait(false);
        return link is null
            ? null
            : new
            {
                link.ChatId,
                link.ChatName,
                LinkedAt = link.LinkedAt?.ToDateTimeOffset(),
                link.SilentTypes,
                link.OffTypes,
                UpdatedAt = link.UpdatedAt.ToDateTimeOffset(),
            };
    }
}

/// <summary><c>eventInvitations</c>: the events the user is invited to and their answers, by event id (other invitees are not the user's data).</summary>
internal sealed class EventInvitationsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "eventInvitations";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.EventAttendees.AsNoTracking().Where(a => a.UserId == user.UserId)
            .OrderBy(a => a.InvitedAt).ThenBy(a => a.EventId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(a => new
        {
            a.EventId,
            a.Optional,
            Answer = a.Status switch
            {
                AttendeeStatus.Accepted => "accepted",
                AttendeeStatus.Declined => "declined",
                AttendeeStatus.Tentative => "tentative",
                _ => null,
            },
            InvitedAt = a.InvitedAt.ToDateTimeOffset(),
            RespondedAt = a.RespondedAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>apiTokens</c>: the user's tokens with their displayed start, never the token or its hash.</summary>
internal sealed class ApiTokensExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "apiTokens";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.ApiTokens.AsNoTracking().Where(t => t.UserId == user.UserId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(t => new
        {
            t.Id,
            t.Name,
            t.Prefix,
            t.Scopes,
            CreatedAt = t.CreatedAt.ToDateTimeOffset(),
            ExpiresAt = t.ExpiresAt?.ToDateTimeOffset(),
            LastUsedAt = t.LastUsedAt?.ToDateTimeOffset(),
            RevokedAt = t.RevokedAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>appPasswords</c>: the calendar apps the user set up, never the passwords or their hashes.</summary>
internal sealed class AppPasswordsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "appPasswords";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.AppPasswords.AsNoTracking().Where(p => p.UserId == user.UserId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(p => new
        {
            p.Id,
            p.Name,
            CreatedAt = p.CreatedAt.ToDateTimeOffset(),
            LastUsedAt = p.LastUsedAt?.ToDateTimeOffset(),
            RevokedAt = p.RevokedAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>calDavAccounts</c>: the connected accounts on other servers and their linked calendars, never the passwords.</summary>
internal sealed class CalDavAccountsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "calDavAccounts";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.CalDavConnections.AsNoTracking().Include(c => c.Links).Where(c => c.UserId == user.UserId)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(c => new
        {
            c.Id,
            c.Name,
            c.ServerUrl,
            c.Username,
            CreatedAt = c.CreatedAt.ToDateTimeOffset(),
            Calendars = c.Links.OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).Select(l => new
            {
                l.Id,
                l.Name,
                l.Url,
                Mode = l.Mode switch
                {
                    CalDavLinkMode.TwoWay => "two_way",
                    CalDavLinkMode.PullOnly => "pull_only",
                    _ => "live_only",
                },
                l.CalendarId,
                CreatedAt = l.CreatedAt.ToDateTimeOffset(),
                LastSuccessAt = l.LastSuccessAt?.ToDateTimeOffset(),
            }),
        });
    }
}

/// <summary><c>icsSubscriptions</c>: the subscriptions the user added; of the address, often a secret, only the host.</summary>
internal sealed class IcsSubscriptionsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "icsSubscriptions";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.IcsSubscriptions.AsNoTracking().Where(s => s.CreatedBy == user.UserId)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(s => new
        {
            s.Id,
            s.CalendarId,
            s.Name,
            new Uri(s.Url).Host,
            s.IntervalMinutes,
            s.Enabled,
            CreatedAt = s.CreatedAt.ToDateTimeOffset(),
            LastSuccessAt = s.LastSuccessAt?.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>webImports</c>: imports from web pages the user set up. The entries come from public pages, not from the user.</summary>
internal sealed class WebImportsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "webImports";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.WebImportSources.AsNoTracking().Where(s => s.CreatedBy == user.UserId)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(s => new
        {
            s.Id,
            s.CalendarId,
            s.Name,
            s.Url,
            s.Hints,
            s.IntervalHours,
            s.IsPaused,
            TermsAcceptedAt = s.TermsAcceptedAt.ToDateTimeOffset(),
            CreatedAt = s.CreatedAt.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>categoryFilter</c>: the user's category filter.</summary>
internal sealed class EventFilterExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "categoryFilter";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken) =>
        await db.EventFilters.AsNoTracking().Where(f => f.UserId == user.UserId).Select(f => f.Categories)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? [];
}

/// <summary><c>reminders</c>: the user's reminders, by event id.</summary>
internal sealed class RemindersExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "reminders";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken) =>
        await db.EventReminders.AsNoTracking().Where(r => r.UserId == user.UserId)
            .OrderBy(r => r.EventId).ThenBy(r => r.MinutesBefore).Select(r => new { r.EventId, r.MinutesBefore })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary><c>emailNotifications</c>: the types of notifications the user does not want by email, and the digest; null = never changed.</summary>
internal sealed class EmailNotificationsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "emailNotifications";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var row = await db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == user.UserId, cancellationToken).ConfigureAwait(false);
        return row is null ? null : new { OffTypes = row.EmailOffTypes, Digest = DigestFrequencies.Format(row.Digest) };
    }
}

/// <summary><c>pushNotifications</c>: the types turned off for devices and the browsers that get notifications, by push service; never the address or keys.</summary>
internal sealed class PushNotificationsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "pushNotifications";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var offTypes = await db.NotificationPreferences.AsNoTracking().Where(p => p.UserId == user.UserId).Select(p => p.PushOffTypes)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? [];
        var rows = await db.PushSubscriptions.AsNoTracking().Where(s => s.UserId == user.UserId)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new
        {
            OffTypes = offTypes,
            Devices = rows.Select(s => new { Service = new Uri(s.Endpoint).Host, CreatedAt = s.CreatedAt.ToDateTimeOffset() }),
        };
    }
}

/// <summary><c>webhooks</c>: the user's webhooks, never the signing secret; of the address, which can hold one, only the host.</summary>
internal sealed class WebhooksExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "webhooks";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.Webhooks.AsNoTracking().Where(w => w.OwnerId == user.UserId)
            .OrderBy(w => w.CreatedAt).ThenBy(w => w.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(w => new
        {
            w.Id,
            w.Name,
            new Uri(w.Url).Host,
            w.CalendarIds,
            w.Events,
            Enabled = w.DisabledAt is null,
            CreatedAt = w.CreatedAt.ToDateTimeOffset(),
        });
    }
}

/// <summary><c>subscriptions</c>: the user's own paid plans, ended ones included; invoices and payment data are only at the payment provider.</summary>
internal sealed class SubscriptionsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "subscriptions";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectType == BillingSubjectType.User && s.SubjectId == user.UserId)
            .OrderBy(s => s.StartedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(State);
    }

    public static object State(Subscription s) => new
    {
        Plan = EntitlementErrors.PlanName(s.Plan),
        AddOn = s.AddOn?.ToString().ToLowerInvariant(),
        Interval = s.Interval.ToString().ToLowerInvariant(),
        Status = SubscriptionStatuses.Format(s.Status),
        StartedAt = s.StartedAt.ToDateTimeOffset(),
        CurrentPeriodEnd = s.CurrentPeriodEnd?.ToDateTimeOffset(),
        CancelAt = s.CancelAt?.ToDateTimeOffset(),
        EndedAt = s.EntitledUntil?.ToDateTimeOffset(),
        Seats = s.Seats,
    };
}

/// <summary><c>planGrants</c>: paid plans an admin gave the user (docs/product/plans.md "Plans given by an admin"), without the admins' notes.</summary>
internal sealed class PlanGrantsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "planGrants";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.PlanGrants.AsNoTracking()
            .Where(g => g.SubjectType == BillingSubjectType.User && g.SubjectId == user.UserId)
            .OrderBy(g => g.CreatedAt).ThenBy(g => g.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(State);
    }

    public static object State(PlanGrant g) => new
    {
        Plan = EntitlementErrors.PlanName(g.Plan),
        AddOn = g.AddOn?.ToString().ToLowerInvariant(),
        g.MaxBrands,
        g.MaxPagesPerBrand,
        CreatedAt = g.CreatedAt.ToDateTimeOffset(),
        EndsAt = g.EndsAt?.ToDateTimeOffset(),
        RevokedAt = g.RevokedAt?.ToDateTimeOffset(),
    };
}

/// <summary><c>organizations</c>: the user's memberships; for its owners also the paid plan.</summary>
internal sealed class OrganizationsExportSection(IAppDbContext db) : IDataExportSection
{
    public string Name => "organizations";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var memberships = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == user.UserId)
            .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.Role, m.JoinedAt })
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var owned = memberships.Where(m => m.Role == OrganizationRole.Owner).Select(m => m.Id).ToList();
        var subscriptions = (await db.Subscriptions.AsNoTracking()
            .Where(s => s.SubjectType == BillingSubjectType.Organization && owned.Contains(s.SubjectId))
            .OrderBy(s => s.StartedAt).ThenBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(s => s.SubjectId);
        var grants = (await db.PlanGrants.AsNoTracking()
            .Where(g => g.SubjectType == BillingSubjectType.Organization && owned.Contains(g.SubjectId))
            .OrderBy(g => g.CreatedAt).ThenBy(g => g.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(g => g.SubjectId);
        return memberships.Select(m => new
        {
            m.Id,
            m.Name,
            Role = OrganizationRoles.Format(m.Role),
            JoinedAt = m.JoinedAt.ToDateTimeOffset(),
            Subscriptions = subscriptions[m.Id].Select(SubscriptionsExportSection.State),
            PlanGrants = grants[m.Id].Select(PlanGrantsExportSection.State),
        });
    }
}
