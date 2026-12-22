using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Application.Events;

/// <summary>
/// The content of an event or series (with its exceptions) as stored in <c>event_revisions.snapshot</c>: wall-clock
/// times only, instants are derived again. Members may be added (missing ones read as null), never renamed.
/// </summary>
internal sealed record EventSnapshot(
    string Title,
    string? CoverTitle,
    string? Description,
    string? Location,
    string? Url,
    EventStatus Status,
    EventTransparency Transparency,
    string? Color,
    IReadOnlyList<string> Categories,
    bool AllDay,
    string Start,
    string End,
    string? TimeZone,
    string? Rrule,
    IReadOnlyList<string> RDates,
    IReadOnlyList<string> ExDates,
    IReadOnlyList<EventSnapshot.Exception> Exceptions)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(Event ev) => JsonSerializer.Serialize(Of(ev), _json);

    public static EventSnapshot Parse(string json) => JsonSerializer.Deserialize<EventSnapshot>(json, _json)!;

    /// <summary>The JSON as <see cref="Serialize"/> writes it: the database may order and space it differently.</summary>
    public static string Normalize(string json) => JsonSerializer.Serialize(Parse(json), _json);

    private static EventSnapshot Of(Event ev) =>
        new(
            ev.Title,
            ev.CoverTitle,
            ev.Description,
            ev.Location,
            ev.Url,
            ev.Status,
            ev.Transparency,
            ev.Color,
            [.. ev.Categories],
            ev.AllDay,
            Format(ev.StartLocal, ev.StartDate),
            Format(ev.EndLocal, ev.EndDate),
            ev.TimeZone,
            ev.Rrule,
            [.. ev.RDates.Select(Format)],
            [.. ev.ExDates.Select(Format)],
            [.. ev.Exceptions.OrderBy(x => x.RecurrenceId).Select(x => new Exception(
                Format(x.RecurrenceId),
                x.Cancelled,
                x.Title,
                x.CoverTitle,
                x.Description,
                x.Location,
                x.Status,
                x.Transparency,
                x.IsMoved ? Format(x.StartLocal, x.StartDate) : null,
                x.IsMoved ? Format(x.EndLocal, x.EndDate) : null))]);

    /// <summary>
    /// Puts the content into <paramref name="ev"/>, except for the exceptions (<see cref="ToExceptions"/>). Instants
    /// follow today's time zone rules.
    /// </summary>
    public void ApplyTo(Event ev)
    {
        ev.Title = Title;
        ev.CoverTitle = CoverTitle;
        ev.Description = Description;
        ev.Location = Location;
        ev.Url = Url;
        ev.Status = Status;
        ev.Transparency = Transparency;
        ev.Color = Color;
        ev.Categories = [.. Categories];
        ev.SetTimes(Times(Start, End));
        ev.Rrule = Rrule;
        ev.RDates = [.. RDates.Select(ParseLocal)];
        ev.ExDates = [.. ExDates.Select(ParseLocal)];
    }

    public IReadOnlyList<EventExceptionEntry> ToExceptions(Instant now) =>
        [.. Exceptions.Select(x =>
        {
            var entry = new EventExceptionEntry
            {
                Id = Guid.CreateVersion7(),
                RecurrenceId = ParseLocal(x.RecurrenceId),
                Cancelled = x.Cancelled,
                Title = x.Title,
                CoverTitle = x.CoverTitle,
                Description = x.Description,
                Location = x.Location,
                Status = x.Status,
                Transparency = x.Transparency,
                CreatedAt = now,
                UpdatedAt = now,
            };
            entry.Move(x.Start is null ? null : Times(x.Start, x.End!));
            return entry;
        })];

    private EventTimes Times(string start, string end) =>
        (AllDay
            ? EventTimes.AllDayEvent(LocalDatePattern.Iso.Parse(start).Value, LocalDatePattern.Iso.Parse(end).Value)
            : EventTimes.Timed(ParseLocal(start), ParseLocal(end), DateTimeZoneProviders.Tzdb[TimeZone!]))
        ?? throw new InvalidOperationException("The stored times of a revision are invalid.");

    private static string Format(LocalDateTime? local, LocalDate? date) =>
        date is { } d ? LocalDatePattern.Iso.Format(d) : Format(local!.Value);

    private static string Format(LocalDateTime value) => LocalDateTimePattern.ExtendedIso.Format(value);

    private static LocalDateTime ParseLocal(string value) => LocalDateTimePattern.ExtendedIso.Parse(value).Value;

    /// <summary>A modified or cancelled occurrence.</summary>
    internal sealed record Exception(
        string RecurrenceId,
        bool Cancelled,
        string? Title,
        string? CoverTitle,
        string? Description,
        string? Location,
        EventStatus? Status,
        EventTransparency? Transparency,
        string? Start,
        string? End);
}
