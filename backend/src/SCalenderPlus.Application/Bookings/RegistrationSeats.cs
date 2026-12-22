using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Branding;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Application.Bookings;

/// <summary>
/// Places of the dates of an event page. Whoever takes or frees one holds <see cref="LockAsync"/>, so a date never
/// has more confirmed guests than places.
/// </summary>
public sealed class RegistrationSeats(IAppDbContext db, EventQueryService events, BookingEmails emails, PageBranding branding, IEmailOutbox outbox, IOptions<EmailOptions> emailOptions, IClock clock)
{
    /// <summary>Serializes everything about the registrations of an event until the transaction ends.</summary>
    internal Task LockAsync(Guid eventId, CancellationToken cancellationToken) => db.LockAsync(eventId, cancellationToken);

    /// <summary>Tells the guest about a change of their registration, when there is an address and the instance sends mail.</summary>
    internal async Task NotifyAsync(BookingPage page, Booking booking, CancellationToken cancellationToken)
    {
        if (booking.Email is not null && emailOptions.Value.Enabled)
        {
            outbox.Queue(emails.RegistrationChanged(page, booking, (await branding.OfAsync(page, cancellationToken).ConfigureAwait(false)).Brand));
        }
    }

    internal static IQueryable<Booking> Active(IAppDbContext db, Guid eventId, LocalDateTime? recurrenceId) =>
        db.Bookings.Where(b => b.Registration && b.EventId == eventId && b.RecurrenceId == recurrenceId && b.CancelledAt == null);

    internal async Task<int> ConfirmedAsync(Guid eventId, LocalDateTime? recurrenceId, CancellationToken cancellationToken) =>
        await Active(db, eventId, recurrenceId).CountAsync(b => b.Status == BookingStatus.Confirmed, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Gives free places of the dates of <paramref name="eventIds"/> to the waiting list, first come first served.
    /// Pages with approval leave that to the host. Call it in the transaction, after saving what freed the places.
    /// </summary>
    internal async Task PromoteAsync(BookingPage page, IEnumerable<Guid> eventIds, CancellationToken cancellationToken)
    {
        if (page.Kind != BookingPageKind.Event || page.RequiresApproval)
        {
            return;
        }

        var now = clock.Now();
        foreach (var eventId in eventIds.Distinct().Order())
        {
            await LockAsync(eventId, cancellationToken).ConfigureAwait(false);
            var waiting = await db.Bookings
                .Where(b => b.Registration && b.PageId == page.Id && b.EventId == eventId && b.CancelledAt == null && b.Status == BookingStatus.Waitlisted)
                .OrderBy(b => b.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (waiting.Count == 0
                || await db.BookingPageEvents.AsNoTracking().SingleOrDefaultAsync(e => e.PageId == page.Id && e.EventId == eventId, cancellationToken).ConfigureAwait(false) is not { } link)
            {
                continue;
            }

            var ev = (await events.WithExceptionsForLifecycleAsync([eventId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
            foreach (var date in waiting.GroupBy(b => b.RecurrenceId))
            {
                var (start, end, cancelled) = Registrations.DateOf(date.First(), ev);
                if (cancelled || start <= now)
                {
                    continue;
                }

                var free = (link.MaxAttendees ?? page.MaxAttendees) is { } max
                    ? max - await ConfirmedAsync(eventId, date.Key, cancellationToken).ConfigureAwait(false)
                    : int.MaxValue;
                foreach (var booking in date.Take(Math.Max(0, free)))
                {
                    booking.Status = BookingStatus.Confirmed;
                    (booking.StartUtc, booking.EndUtc) = (start, end);
                    await NotifyAsync(page, booking, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
