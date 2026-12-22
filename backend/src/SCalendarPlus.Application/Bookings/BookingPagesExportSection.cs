using Microsoft.EntityFrameworkCore;
using NodaTime.Text;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Permissions;

namespace SCalendarPlus.Application.Bookings;

/// <summary>
/// <c>bookingPages</c>: the pages the user created and still manages, with their appointments as in the app; never
/// the guests' links (only their hash is stored) and IP addresses (only against spam). Of appointments in a remote
/// calendar only the time is here; the guest's data is in that calendar.
/// </summary>
internal sealed class BookingPagesExportSection(IAppDbContext db, BookingPageService pages, BookingService bookings) : IDataExportSection
{
    public string Name => "bookingPages";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var userId = user.UserId!.Value;
        var result = new List<object>();
        foreach (var (page, busyCalendarIds, _) in (await pages.ListAsync(userId, null, cancellationToken).ConfigureAwait(false)).Where(v => v.Page.CreatedBy == userId))
        {
            result.Add(new
            {
                page.Id,
                page.CalendarId,
                Kind = page.Kind.ToString().ToLowerInvariant(),
                page.RequiresApproval,
                page.MaxAttendees,
                page.Waitlist,
                Events = await db.BookingPageEvents.Where(l => l.PageId == page.Id).OrderBy(l => l.CreatedAt).Select(l => new { l.EventId, l.MaxAttendees }).ToListAsync(cancellationToken).ConfigureAwait(false),
                page.Slug,
                page.Language,
                page.Title,
                page.Description,
                page.Location,
                page.Translations,
                page.Active,
                page.TakenDownAt,
                page.TimeZone,
                page.DurationMinutes,
                page.SlotIntervalMinutes,
                page.BufferBeforeMinutes,
                page.BufferAfterMinutes,
                page.MinNoticeMinutes,
                page.MaxDaysAhead,
                page.MaxPerDay,
                page.AllDayEventsBlock,
                page.DetailsInEvent,
                page.NameInEvent,
                page.GuestDataDays,
                page.Controller,
                page.PrivacyUrl,
                page.DefaultCountry,
                page.RemoteOnly,
                page.BrandId,
                BusyCalendarIds = busyCalendarIds,
                WeeklyHours = page.Hours.Weekly.OrderBy(d => d.Key).Select(d => new { Day = d.Key.ToString().ToLowerInvariant(), Ranges = Ranges(d.Value) }),
                DateHours = page.Hours.Dates.Select(d => new { Date = LocalDatePattern.Iso.Format(d.Date), Ranges = Ranges(d.Ranges) }),
                Fields = page.Form.Fields.Select(f => new
                {
                    f.Key,
                    Type = BookingFieldTypes.Format(f.Type),
                    f.Label,
                    f.Help,
                    f.Required,
                    f.Hidden,
                    f.MinLength,
                    f.MaxLength,
                    f.Min,
                    f.Max,
                    f.Options,
                    f.ShowIf,
                    f.Translations,
                }),
                CreatedAt = page.CreatedAt.ToDateTimeOffset(),
                UpdatedAt = page.UpdatedAt.ToDateTimeOffset(),
                Bookings = await BookingsAsync(userId, page.Id, cancellationToken).ConfigureAwait(false),
            });
        }

        return result;
    }

    private static IEnumerable<string> Ranges(IEnumerable<MinuteRange> ranges) => ranges.Select(r => $"{MinuteRange.Format(r.Start)}-{MinuteRange.Format(r.End)}");

    private async Task<List<object>> BookingsAsync(Guid userId, Guid pageId, CancellationToken cancellationToken)
    {
        var result = new List<object>();
        Guid? after = null;
        IReadOnlyList<BookingView> items;
        do
        {
            items = (await bookings.ListAsync(userId, pageId, new PageRequest(PageRequest.MaxLimit, after), cancellationToken: cancellationToken).ConfigureAwait(false)).Items;
            foreach (var view in items)
            {
                var b = view.Booking;
                after = b.Id;
                result.Add(new
                {
                    b.Id,
                    b.EventId,
                    b.RecurrenceId,
                    Remote = b.IsRemote,
                    Start = view.Start.ToDateTimeOffset(),
                    End = view.End.ToDateTimeOffset(),
                    b.Name,
                    b.Email,
                    b.Customer,
                    Answers = b.Answers.Items.Select(a => new { a.Key, Type = BookingFieldTypes.Format(a.Type), a.Label, a.Text, a.Address, Files = a.Files?.Select(f => new { f.Name, f.Size }) }),
                    Status = view.Cancelled ? "cancelled" : b.Status.ToString().ToLowerInvariant(),
                    b.HostMessage,
                    CancelledBy = b.CancelledBy?.ToString().ToLowerInvariant(),
                    CreatedAt = b.CreatedAt.ToDateTimeOffset(),
                });
            }
        }
        while (items.Count == PageRequest.MaxLimit);
        return result;
    }
}
