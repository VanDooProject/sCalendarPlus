using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Core.WebImport;

/// <summary>Parts of an event an import can change.</summary>
[Flags]
public enum ImportFields
{
    None = 0,
    Title = 1,
    Times = 2,
    Location = 4,
    Description = 8,
    Url = 16,
    Status = 32,
    All = Title | Times | Location | Description | Url | Status,
}

/// <summary>
/// The normalized content of an entry, stored as JSON. Timed entries have local date-times
/// (<c>yyyy-MM-ddTHH:mm:ss</c>) in <see cref="TimeZone"/>, all-day ones dates (the end is exclusive).
/// </summary>
public sealed record ImportedEvent(
    string Title,
    bool AllDay,
    string Start,
    string End,
    string? TimeZone,
    string? Location,
    string? Description,
    string? Url,
    EventStatus Status)
{
    /// <summary>The resolved times; null when they are not valid.</summary>
    public EventTimes? ToTimes()
    {
        if (AllDay)
        {
            var from = LocalDatePattern.Iso.Parse(Start);
            var to = LocalDatePattern.Iso.Parse(End);
            return from.Success && to.Success && EventTimes.IsSupported(from.Value) && EventTimes.IsSupported(to.Value)
                ? EventTimes.AllDayEvent(from.Value, to.Value)
                : null;
        }

        var start = LocalDateTimePattern.ExtendedIso.Parse(Start);
        var end = LocalDateTimePattern.ExtendedIso.Parse(End);
        var zone = TimeZone is null ? null : DateTimeZoneProviders.Tzdb.GetZoneOrNull(TimeZone);
        return start.Success && end.Success && zone is not null && EventTimes.IsSupported(start.Value.Date) && EventTimes.IsSupported(end.Value.Date)
            ? EventTimes.Timed(start.Value, end.Value, zone)
            : null;
    }

    /// <summary>The importable content of an event.</summary>
    public static ImportedEvent Of(Event ev)
    {
        ArgumentNullException.ThrowIfNull(ev);
        return new ImportedEvent(ev.Title, ev.AllDay, FormatStart(ev.Times), FormatEnd(ev.Times), ev.TimeZone, ev.Location, ev.Description, ev.Url, ev.Status);
    }

    public ImportedEvent WithTimes(EventTimes times)
    {
        ArgumentNullException.ThrowIfNull(times);
        return this with { AllDay = times.AllDay, Start = FormatStart(times), End = FormatEnd(times), TimeZone = times.TimeZone };
    }

    /// <summary>The fields in which <paramref name="other"/> differs.</summary>
    public ImportFields DifferencesTo(ImportedEvent other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return (Title == other.Title ? 0 : ImportFields.Title)
            | (AllDay == other.AllDay && Start == other.Start && End == other.End && TimeZone == other.TimeZone ? 0 : ImportFields.Times)
            | (Location == other.Location ? 0 : ImportFields.Location)
            | (Description == other.Description ? 0 : ImportFields.Description)
            | (Url == other.Url ? 0 : ImportFields.Url)
            | (Status == other.Status ? 0 : ImportFields.Status);
    }

    /// <summary>This content with <paramref name="fields"/> taken from <paramref name="other"/>.</summary>
    public ImportedEvent With(ImportFields fields, ImportedEvent other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var times = fields.HasFlag(ImportFields.Times) ? other : this;
        return new ImportedEvent(
            fields.HasFlag(ImportFields.Title) ? other.Title : Title,
            times.AllDay,
            times.Start,
            times.End,
            times.TimeZone,
            fields.HasFlag(ImportFields.Location) ? other.Location : Location,
            fields.HasFlag(ImportFields.Description) ? other.Description : Description,
            fields.HasFlag(ImportFields.Url) ? other.Url : Url,
            fields.HasFlag(ImportFields.Status) ? other.Status : Status);
    }

    private static string FormatStart(EventTimes t) =>
        t.AllDay ? LocalDatePattern.Iso.Format(t.StartDate!.Value) : LocalDateTimePattern.ExtendedIso.Format(t.StartLocal!.Value);

    private static string FormatEnd(EventTimes t) =>
        t.AllDay ? LocalDatePattern.Iso.Format(t.EndDate!.Value) : LocalDateTimePattern.ExtendedIso.Format(t.EndLocal!.Value);
}
