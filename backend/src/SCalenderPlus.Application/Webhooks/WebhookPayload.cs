using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime.Text;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.Events;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Webhooks;

namespace SCalenderPlus.Application.Webhooks;

/// <summary>
/// The JSON body <c>{ id, type, occurredAt, data }</c>. <c>data</c> has the members of the API's representation that
/// most receivers need, under the same names; null members are left out. Below <c>read</c> an event has its times and cover title only.
/// </summary>
public static class WebhookPayload
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // JSON body, never embedded in HTML
    };

    public static string Create(WebhookDelivery delivery, object data)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return JsonSerializer.Serialize(new { delivery.Id, delivery.Type, OccurredAt = delivery.OccurredAt.ToDateTimeOffset(), Data = data }, _json);
    }

    public static object Deleted(Guid eventId, Guid calendarId) => new { Id = eventId, CalendarId = calendarId };

    public static object Calendar(Calendar calendar, CalendarLevel level)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        return new
        {
            calendar.Id,
            calendar.Name,
            calendar.Description,
            calendar.Color,
            calendar.DefaultTimeZone,
            Frozen = calendar.FrozenAt is not null,
            MyLevel = PermissionLevels.Format(level),
        };
    }

    public static object Event(EventView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var ev = view.Event;
        var busy = EventVisibility.IsBusyOnly(view.Level);
        var times = ev.Times;
        return new
        {
            ev.Id,
            ev.CalendarId,
            Uid = busy ? null : ev.Uid,
            Title = busy ? null : ev.Title,
            ev.CoverTitle, // for busy viewers too, like the API
            Description = busy ? null : ev.Description,
            Location = busy ? null : ev.Location,
            Url = busy ? null : ev.Url,
            Status = busy ? null : Lower(ev.Status),
            Start = Time(times, start: true),
            End = Time(times, start: false),
            times.AllDay,
            Transparency = Lower(ev.Transparency),
            Recurrence = ev.Rrule is null
                ? null
                : new
                {
                    ev.Rrule,
                    Rdates = ev.RDates.Count > 0 ? RecurrenceValues.Format(ev.RDates, ev.AllDay) : null,
                    Exdates = ev.ExDates.Count > 0 ? RecurrenceValues.Format(ev.ExDates, ev.AllDay) : null,
                },
            Sequence = busy ? (int?)null : ev.Sequence,
            UpdatedAt = busy ? (DateTimeOffset?)null : ev.UpdatedAt.ToDateTimeOffset(),
            MyLevel = PermissionLevels.Format(view.Level),
        };
    }

    private static object Time(EventTimes times, bool start) => times.AllDay
        ? new { Date = LocalDatePattern.Iso.Format((start ? times.StartDate : times.EndDate)!.Value) }
        : new
        {
            DateTime = LocalDateTimePattern.ExtendedIso.Format((start ? times.StartLocal : times.EndLocal)!.Value),
            times.TimeZone,
            Utc = (start ? times.StartUtc : times.EndUtc).ToDateTimeOffset(),
        };

#pragma warning disable CA1308 // API values are lowercase
    private static string Lower<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();
#pragma warning restore CA1308
}
