using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Feeds;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Feeds;
using SCalenderPlus.Core.Permissions;

namespace SCalenderPlus.Application.Accounts;

/// <summary>
/// One top-level member of the export's <c>data.json</c>. Every module that stores personal data registers one
/// (<c>AddScoped&lt;IDataExportSection, …&gt;</c> where its services are registered for the worker). Leave out secrets
/// and their hashes, and what the user may not see in the app.
/// </summary>
public interface IDataExportSection
{
    /// <summary>The camelCase member name; unique.</summary>
    string Name { get; }

    /// <summary>An object or a list, serialized as camelCase JSON.</summary>
    Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken);
}

/// <summary>
/// Builds the zip of a personal data export: <c>data.json</c> (every <see cref="IDataExportSection"/> and the
/// events) and one iCalendar file per calendar. Events go through the permission engine as the user and only
/// with level <c>read</c> or above: busy times of others are left out. Events the user created but can no longer
/// read are listed without their content, which others may have changed since.
/// </summary>
public sealed class DataExportBuilder(
    IAppDbContext db,
    CalendarAccessLoader access,
    EventQueryService events,
    IEnumerable<IDataExportSection> sections,
    IOptions<AppOptions> app,
    IOptions<BrandOptions> brand,
    IClock clock)
{
    public const string DataFile = "data.json";
    public const string CalendarFolder = "calendars/";
    public const string SharedWithMeFile = CalendarFolder + "shared-with-me.ics";

    /// <summary>Bump when members of <c>data.json</c> change their meaning.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // a file for people, never embedded in HTML
    };

    public async Task<byte[]> BuildAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var user = await access.PrincipalAsync(userId, cancellationToken).ConfigureAwait(false);
        var visible = await access.VisibleAsync(user, cancellationToken: cancellationToken).ConfigureAwait(false);
        var found = await events.FeedAsync(
            user,
            [.. visible.Select(v => (v.Calendar, v.Acl))],
            sharedWithMe: true,
            [.. visible.Select(v => v.Calendar.Id)],
            Instant.FromUtc(1, 1, 1, 0, 0),
            int.MaxValue,
            cancellationToken).ConfigureAwait(false);
        var readable = found.Where(v => v.Level >= EventLevel.Read).OrderBy(v => v.Event.StartUtc).ThenBy(v => v.Event.Id).ToList();
        var created = await events.CreatedByAsync(userId, cancellationToken).ConfigureAwait(false);
        var readableIds = readable.Select(v => v.Event.Id).ToHashSet();

        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["formatVersion"] = FormatVersion,
            ["createdAt"] = now.ToDateTimeOffset(),
        };
        foreach (var section in sections)
        {
            data.Add(section.Name, await section.BuildAsync(user, cancellationToken).ConfigureAwait(false));
        }

        data["events"] = await EventsAsync(userId, readable, cancellationToken).ConfigureAwait(false);
        // Only those of readable events, like the app, since their texts name the event. No links: that of a group invite holds its secret.
        data["notifications"] = (await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(n => n.EventId is not { } id || readableIds.Contains(id))
            .Select(n => new { n.Type, n.EventId, n.Title, n.Text, CreatedAt = n.CreatedAt.ToDateTimeOffset(), ReadAt = n.ReadAt?.ToDateTimeOffset() });
        data["createdEventsWithoutAccess"] = created.Where(e => !readableIds.Contains(e.Id)).Select(e => new { e.Id, CreatedAt = e.CreatedAt.ToDateTimeOffset() });

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var entry = zip.CreateEntry(DataFile).Open())
            {
                await JsonSerializer.SerializeAsync(entry, data, _json, cancellationToken).ConfigureAwait(false);
            }

            var byCalendar = readable.Where(v => !v.SharedWithMe).ToLookup(v => v.Event.CalendarId);
            foreach (var (calendar, _, level) in visible.Where(v => v.Level >= CalendarLevel.Read || byCalendar[v.Calendar.Id].Any()))
            {
                await WriteIcsAsync(zip, FileName(calendar.Name, calendar.Id), calendar.Name, calendar.DefaultTimeZone, byCalendar[calendar.Id], now, cancellationToken).ConfigureAwait(false);
            }

            var shared = readable.Where(v => v.SharedWithMe).ToList();
            if (shared.Count > 0)
            {
                await WriteIcsAsync(zip, SharedWithMeFile, FeedTexts.English.SharedWithMe, "UTC", shared, now, cancellationToken).ConfigureAwait(false);
            }
        }

        return buffer.ToArray();
    }

    /// <summary><c>calendars/{name}-{id}.ics</c> with letters and digits of the name only: safe on every file system and unique.</summary>
    public static string FileName(string calendarName, Guid calendarId)
    {
        ArgumentNullException.ThrowIfNull(calendarName);
        var name = new StringBuilder(calendarName.Length);
        foreach (var c in calendarName)
        {
            if (char.IsLetterOrDigit(c))
            {
                name.Append(c);
            }
            else if (name.Length > 0 && name[^1] != '-')
            {
                name.Append('-');
            }
        }

        var prefix = name.ToString().Trim('-');
        return $"{CalendarFolder}{(prefix.Length == 0 ? "calendar" : prefix)}-{calendarId.ToString("N")[^8..]}.ics";
    }

    private async Task WriteIcsAsync(ZipArchive zip, string path, string name, string timeZone, IEnumerable<EventView> views, Instant now, CancellationToken cancellationToken)
    {
        var url = app.Value.PublicBaseUrl;
        var document = new FeedDocument(
            name,
            timeZone,
            FeedTexts.English,
            FeedLabelMode.None,
            NativeUids: path != SharedWithMeFile, // UIDs are unique per calendar only
            AccessProperties: false,
            brand.Value.ProductName,
            new Uri(url.EndsWith('/') ? url : url + "/", UriKind.Absolute),
            now,
            [.. views.Select(v => new FeedItem(v.Event, v.Level))]);
        await using var entry = zip.CreateEntry(path).Open();
        await entry.WriteAsync(Encoding.UTF8.GetBytes(FeedRenderer.Render(document)), cancellationToken).ConfigureAwait(false);
    }

    private async Task<object> EventsAsync(Guid userId, List<EventView> views, CancellationToken cancellationToken)
    {
        // Who may see an event is for those who manage it (like GET /events/{id}/overrides).
        var managed = views.Where(v => v.Level == EventLevel.Manage && v.Event.HasOverrides).Select(v => v.Event.Id).ToList();
        var overrides = (await db.EventOverrides.AsNoTracking().Where(o => managed.Contains(o.EventId)).OrderBy(o => o.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(o => o.EventId);

        // Here instead of in a section: calendar apps repeat the event's title in them, so only with level read or above.
        var ids = views.Select(v => v.Event.Id).ToHashSet();
        var alarms = (await db.EventAlarms.AsNoTracking().Where(a => a.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(a => ids.Contains(a.EventId)).ToDictionary(a => a.EventId, a => a.Alarms);
        return views.Select(v =>
        {
            var e = v.Event;
            return new
            {
                e.Id,
                e.CalendarId,
                CreatedByMe = e.CreatorUserId == userId,
                MyLevel = PermissionLevels.Format(v.Level),
                e.Uid,
                e.Title,
                e.CoverTitle,
                e.Description,
                e.Location,
                e.Url,
                Status = e.Status.ToString().ToLowerInvariant(),
                Transparency = e.Transparency.ToString().ToLowerInvariant(),
                e.Color,
                e.Categories,
                e.AllDay,
                Start = Start(e),
                End = End(e),
                e.TimeZone,
                e.Rrule,
                RDates = Dates(e.RDates),
                ExDates = Dates(e.ExDates),
                Exceptions = e.Exceptions.Count == 0 ? null : e.Exceptions.OrderBy(x => x.RecurrenceId).Select(x => Exception(e, x)),
                Permissions = overrides[e.Id].Any()
                    ? overrides[e.Id].Select(o => new { Principal = o.Principal.ToString(), Level = PermissionLevels.Format(o.Level) })
                    : null,
                MyCalendarAppReminders = alarms.GetValueOrDefault(e.Id),
                CreatedAt = e.CreatedAt.ToDateTimeOffset(),
                UpdatedAt = e.UpdatedAt.ToDateTimeOffset(),
            };
        });
    }

    private static object Exception(Event series, EventExceptionEntry entry)
    {
        var occurrence = entry.Cancelled ? null : series.FindOccurrence(entry.RecurrenceId);
        return new
        {
            RecurrenceId = LocalDateTimePattern.GeneralIso.Format(entry.RecurrenceId),
            entry.Cancelled,
            occurrence?.Title,
            occurrence?.CoverTitle,
            occurrence?.Description,
            occurrence?.Location,
        };
    }

    private static string? Start(Event e) =>
        e.AllDay ? LocalDatePattern.Iso.Format(e.StartDate!.Value) : LocalDateTimePattern.GeneralIso.Format(e.StartLocal!.Value);

    private static string? End(Event e) =>
        e.AllDay ? LocalDatePattern.Iso.Format(e.EndDate!.Value) : LocalDateTimePattern.GeneralIso.Format(e.EndLocal!.Value);

    private static IEnumerable<string>? Dates(IList<LocalDateTime> dates) =>
        dates.Count == 0 ? null : dates.Select(LocalDateTimePattern.GeneralIso.Format);
}
