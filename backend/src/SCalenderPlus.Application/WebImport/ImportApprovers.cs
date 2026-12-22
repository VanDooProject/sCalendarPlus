using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Notifications;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Groups;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.WebImport;
using Calendar = SCalenderPlus.Core.Calendars.Calendar;

namespace SCalenderPlus.Application.WebImport;

/// <summary>Finds the people who approve a source's entries and tells them that some are waiting.</summary>
public sealed class ImportApprovers(IAppDbContext db, CalendarAccessLoader access, IUserNotifier notifier, IOptions<AppOptions> app, IOptions<BrandOptions> brand)
{
    public const string ReviewPath = "/approvals";

    /// <summary>At most this many people are told per run (a group can have a thousand members).</summary>
    public const int MaxRecipients = 50;

    private const int MaxListed = 10;

    /// <summary>
    /// Stages the notices in the current unit of work. Recipients: the approvers with notices on who can read the
    /// calendar; its managers when no approver is named, or none of them can approve any more.
    /// </summary>
    public async Task NotifyAsync(WebImportSource source, Calendar calendar, IReadOnlyList<ImportCandidate> waiting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(calendar);
        ArgumentNullException.ThrowIfNull(waiting);
        var recipients = await RecipientsAsync(source, calendar, cancellationToken).ConfigureAwait(false);
        var link = new Uri(new Uri(app.Value.PublicBaseUrl.TrimEnd('/') + "/"), $"{ReviewPath.TrimStart('/')}?source={source.Id}");
        await notifier.QueueAsync(
            recipients,
            NotificationType.ImportApproval,
            user => Render(brand.Value, user.Locale, source, calendar, waiting, link),
            new NotificationSubject(CalendarId: calendar.Id),
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<Guid>> RecipientsAsync(WebImportSource source, Calendar calendar, CancellationToken cancellationToken)
    {
        var acl = (await access.AclsAsync([calendar], cancellationToken).ConfigureAwait(false))[calendar.Id];
        if (source.Approvers.Count > 0)
        {
            var named = await MembersAsync(source.Approvers.Select(a => a.Principal), cancellationToken).ConfigureAwait(false);
            var able = await WithLevelAsync(named, CalendarLevel.Read).ConfigureAwait(false);
            if (able.Count > 0)
            {
                var told = await MembersAsync(source.Approvers.Where(a => a.Notify).Select(a => a.Principal), cancellationToken).ConfigureAwait(false);
                return [.. able.Intersect(told).Order().Take(MaxRecipients)];
            }
        }

        var grants = await db.CalendarGrants.AsNoTracking().Where(g => g.CalendarId == calendar.Id && g.Level >= CalendarLevel.Manage).ToListAsync(cancellationToken).ConfigureAwait(false);
        Principal owner = calendar.OwnerGroupId is { } groupId ? Principal.Group(groupId) : Principal.User(calendar.OwnerUserId!.Value);
        var candidates = await MembersAsync(grants.Select(g => g.Principal).Append(owner), cancellationToken).ConfigureAwait(false);
        return [.. (await WithLevelAsync(candidates, CalendarLevel.Manage).ConfigureAwait(false)).Order().Take(MaxRecipients)];

        async Task<IReadOnlyList<Guid>> WithLevelAsync(IReadOnlyCollection<Guid> userIds, CalendarLevel level) =>
            [.. (await access.CalendarLevelsAsync(userIds, acl, cancellationToken).ConfigureAwait(false)).Where(l => l.Value >= level).Select(l => l.Key)];
    }

    private async Task<IReadOnlyCollection<Guid>> MembersAsync(IEnumerable<Principal> principals, CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        foreach (var principal in principals)
        {
            var id = principal.Id!.Value;
            if (principal.Type == PrincipalType.User)
            {
                ids.Add(id);
                continue;
            }

            var minRole = principal.MinRole ?? GroupRole.Viewer;
            ids.UnionWith(await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id && m.Role >= minRole).Select(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        return ids;
    }

    internal static EmailTemplate Render(BrandOptions brand, string locale, WebImportSource source, Calendar calendar, IReadOnlyList<ImportCandidate> waiting, Uri link)
    {
        var german = string.Equals(locale, "de", StringComparison.Ordinal);
        var count = waiting.Count;
        // What the page says (public), not the event's own content: overrides may hide that from a recipient.
        var lines = waiting.Take(MaxListed).Select(c => $"• {When(c.Original, german)}: {c.Original.Title}{Kind(c.Action, german)}").ToList();
        if (count > MaxListed)
        {
            lines.Add(german ? $"… und {count - MaxListed} weitere" : $"… and {count - MaxListed} more");
        }

        return german
            ? new EmailTemplate(
                brand,
                count == 1 ? $"1 importierter Eintrag wartet auf Freigabe: {calendar.Name}" : $"{count} importierte Einträge warten auf Freigabe: {calendar.Name}",
                ["Hallo,", $"der Import „{source.Name}“ hat Einträge für den Kalender „{calendar.Name}“ gefunden. Sie erscheinen erst nach deiner Freigabe.", .. lines],
                new EmailAction("Einträge prüfen", link))
            {
                Discreet = new EmailTemplate(brand, "Einträge warten auf deine Freigabe", [$"Anzahl: {count}"], new EmailAction("Einträge prüfen", link)),
            }
            : new EmailTemplate(
                brand,
                count == 1 ? $"1 imported entry is waiting for approval: {calendar.Name}" : $"{count} imported entries are waiting for approval: {calendar.Name}",
                ["Hi,", $"the import “{source.Name}” found entries for the calendar “{calendar.Name}”. They only appear there once you approve them.", .. lines],
                new EmailAction("Review entries", link))
            {
                Discreet = new EmailTemplate(brand, "Entries are waiting for your approval", [$"Number of entries: {count}"], new EmailAction("Review entries", link)),
            };
    }

    private static string When(ImportedEvent ev, bool german) =>
        ev.ToTimes() is not { } times ? ev.Start
        : times.AllDay ? DateTexts.Short(times.StartDate!.Value, german)
        : $"{DateTexts.Short(times.StartLocal!.Value.Date, german)}, {times.StartLocal!.Value.ToString("HH:mm", CultureInfo.InvariantCulture)}";

    private static string Kind(ImportAction action, bool german) => (action, german) switch
    {
        (ImportAction.Update, true) => " (Änderung)",
        (ImportAction.Update, false) => " (change)",
        (ImportAction.Cancel, true) => " (nicht mehr auf der Seite)",
        (ImportAction.Cancel, false) => " (no longer on the page)",
        _ => string.Empty,
    };
}
