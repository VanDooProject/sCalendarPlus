using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.WebImport;

namespace SCalenderPlus.Application.WebImport;

/// <summary>A valid entry of a page with its key; <paramref name="Times"/> are resolved.</summary>
public sealed record NormalizedEntry(string Key, ImportedEvent Event, EventTimes Times, double Confidence);

/// <param name="Skipped">Entries dropped as unusable.</param>
/// <param name="Truncated">More entries than the plan allows per run.</param>
public sealed record NormalizedEntries(IReadOnlyList<NormalizedEntry> Items, int Skipped, bool Truncated);

/// <summary>Validates extracted entries and gives them stable keys (docs/architecture/llm-import.md §5, §6).</summary>
public static class ImportNormalizer
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 2000;

    /// <summary>Length of timed entries without an end.</summary>
    public static readonly Period DefaultDuration = Period.FromHours(2);

    /// <summary>Entries further ahead are dropped (usually a misread year).</summary>
    public static readonly Duration Horizon = Duration.FromDays(548);

    private static readonly LocalDateTimePattern[] _local =
    [
        LocalDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mm"),
        LocalDateTimePattern.ExtendedIso,
        LocalDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd' 'HH':'mm"),
        LocalDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd' 'HH':'mm':'ss"),
    ];

    private static readonly OffsetDateTimePattern[] _offset =
    [
        OffsetDateTimePattern.ExtendedIso,
        OffsetDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mm:sso<G>"),
        OffsetDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mmo<G>"),
        OffsetDateTimePattern.CreateWithInvariantCulture("uuuu'-'MM'-'dd'T'HH':'mm':'sso<+HHmm>"),
    ];

    public static NormalizedEntries Normalize(IReadOnlyList<ExtractedEvent> entries, WebImportSource source, Uri pageUrl, Instant now, int maxEntries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(pageUrl);
        var valid = new List<(ExtractedEvent Raw, ImportedEvent Event, EventTimes Times)>();
        foreach (var raw in entries)
        {
            if (Convert(raw, source.TimeZone, pageUrl) is { } entry && !HasEnded(entry.Times) && entry.Times.StartUtc < now + Horizon)
            {
                valid.Add((raw, entry.Event, entry.Times));
            }
        }

        // All-day entries end with the day in the source's zone (their UTC range spans every zone).
        bool HasEnded(EventTimes times) => times.AllDay
            ? times.EndDate <= now.InZone(DateTimeZoneProviders.Tzdb[source.TimeZone]).Date
            : times.EndUtc <= now;

        // An id or link identifies an entry only if no other entry of the page has it (all rows may link to one shop).
        var ids = Unique(valid.Select(v => v.Raw.ExternalId?.Trim()));
        var urls = Unique(valid.Select(v => v.Event.Url));
        var keyed = valid
            .Select(v => new NormalizedEntry(Key(source.Id, v.Raw.ExternalId?.Trim(), v.Event, ids, urls, pageUrl), v.Event, v.Times, Math.Clamp(double.IsFinite(v.Raw.Confidence) ? v.Raw.Confidence : 0, 0, 1)))
            .DistinctBy(e => e.Key) // listed twice on the page
            .OrderBy(e => e.Times.StartUtc).ThenBy(e => e.Key, StringComparer.Ordinal)
            .ToList();
        return new NormalizedEntries([.. keyed.Take(maxEntries)], entries.Count - Math.Min(keyed.Count, maxEntries), keyed.Count > maxEntries);
    }

    private static (ImportedEvent Event, EventTimes Times)? Convert(ExtractedEvent raw, string defaultZone, Uri pageUrl)
    {
        var title = Clean(raw.Title, TitleMaxLength, multiline: false);
        if (title is null || Times(raw, defaultZone) is not { } times || !EventTimes.IsSupported(times.AllDay ? times.StartDate!.Value : times.StartLocal!.Value.Date))
        {
            return null;
        }

        var url = raw.Url?.Trim() is { Length: > 0 and <= Event.UrlMaxLength } link && Uri.TryCreate(pageUrl, link, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsoluteUri
            : pageUrl.AbsoluteUri;
        var content = new ImportedEvent(
            title,
            false,
            string.Empty,
            string.Empty,
            null,
            Clean(raw.Location, 500, multiline: false),
            Clean(raw.Description, DescriptionMaxLength, multiline: true),
            url.Length <= Event.UrlMaxLength ? url : null,
            raw.Status switch { "cancelled" => EventStatus.Cancelled, "postponed" => EventStatus.Tentative, _ => EventStatus.Confirmed });
        return (content.WithTimes(times), times);
    }

    private static EventTimes? Times(ExtractedEvent raw, string defaultZone)
    {
        var zone = (raw.TimeZone is { Length: > 0 and <= Event.TimeZoneMaxLength } id ? DateTimeZoneProviders.Tzdb.GetZoneOrNull(id) : null)
            ?? DateTimeZoneProviders.Tzdb[defaultZone];
        var start = raw.Start?.Trim() ?? string.Empty;
        var end = raw.End?.Trim() ?? string.Empty;
        if (LocalDatePattern.Iso.Parse(start) is { Success: true, Value: var day } || (raw.AllDay && DateTime(start, zone) is { } atTime && Assign(atTime.Date, out day)))
        {
            var last = LocalDatePattern.Iso.Parse(end) is { Success: true, Value: var lastDay } ? lastDay : DateTime(end, zone)?.Date ?? day;
            return !EventTimes.IsSupported(day) || !EventTimes.IsSupported(last) || last == EventTimes.MaxDate
                ? null
                : EventTimes.AllDayEvent(day, (last < day ? day : last).PlusDays(1));
        }

        if (DateTime(start, zone) is not { } from || !EventTimes.IsSupported(from.Date) || from.Date >= EventTimes.MaxDate)
        {
            return null;
        }

        var to = DateTime(end, zone);
        return to is { } until && until > from && EventTimes.IsSupported(until.Date) ? EventTimes.Timed(from, until, zone) : EventTimes.Timed(from, from.Plus(DefaultDuration), zone);
    }

    private static bool Assign(LocalDate value, out LocalDate target)
    {
        target = value;
        return true;
    }

    private static LocalDateTime? DateTime(string value, DateTimeZone zone)
    {
        foreach (var pattern in _local)
        {
            if (pattern.Parse(value) is { Success: true } local)
            {
                return local.Value;
            }
        }

        foreach (var pattern in _offset)
        {
            if (pattern.Parse(value) is { Success: true } offset)
            {
                return offset.Value.InZone(zone).LocalDateTime;
            }
        }

        return null;
    }

    private static string? Clean(string? value, int maxLength, bool multiline)
    {
        if (value is null)
        {
            return null;
        }

        var text = new string([.. value.Select(c => c == '\n' && multiline ? c : char.IsControl(c) ? ' ' : c)]).Trim();
        if (text.Length > maxLength)
        {
            text = text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)].TrimEnd();
        }

        return text.Length == 0 ? null : text;
    }

    private static HashSet<string> Unique(IEnumerable<string?> values) =>
        values.Where(v => !string.IsNullOrEmpty(v)).GroupBy(v => v!, StringComparer.Ordinal).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    private static string Key(Guid sourceId, string? externalId, ImportedEvent ev, HashSet<string> ids, HashSet<string> urls, Uri pageUrl)
    {
        var source = sourceId.ToString();
        return externalId is not null && ids.Contains(externalId) ? ImportText.Hash(source, "id", externalId)
            : ev.Url is { } url && urls.Contains(url) && !string.Equals(url, pageUrl.AbsoluteUri, StringComparison.Ordinal) ? ImportText.Hash(source, "url", url)
            : ImportText.Hash(source, "text", ImportText.Normalize(ev.Title), ev.Start[..10], ImportText.Normalize(ev.Location));
    }
}
