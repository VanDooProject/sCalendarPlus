using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Calendars;
using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Erasures;
using SCalendarPlus.Application.Events;
using SCalendarPlus.Application.Jobs;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Bookings;

namespace SCalendarPlus.Application.Bookings;

/// <summary>
/// The life of guests' data (docs/architecture/booking.md §5): removed some days after the appointment unless the
/// host marked the guest as a current customer, or at once when the host asks for it. Removing deletes the booking
/// and takes name and answers out of its event and deletes the event's older versions; the event itself stays. An
/// event in a remote calendar (§6) belongs to the host there: age does not touch it, only a request of the host
/// deletes it, as a whole.
/// </summary>
public sealed class BookingGuestData(
    IAppDbContext db,
    BookingPageService pages,
    BookingEvents bookingEvents,
    RemoteBookings remote,
    BookingFiles files,
    RegistrationSeats seats,
    EventQueryService events,
    IErasureLog erasures,
    IOptions<BookingPrivacyOptions> options,
    IAuditLog audit,
    IClock clock)
{
    private const int BatchSize = 100;

    /// <summary>
    /// Marks the guest of a booking as a current customer, or ends that: then the days until deletion count from now.
    /// Applies to all bookings with the same email address in the calendar, and new ones take it over.
    /// </summary>
    public Task SetCustomerAsync(Guid actorId, Guid pageId, Guid bookingId, bool customer, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var (page, _, calendar) = await pages.LoadAsync(actorId, pageId, forUpdate: false, ct).ConfigureAwait(false);
            var booking = await FindAsync(pageId, bookingId, ct).ConfigureAwait(false);
            foreach (var each in await SameGuestAsync(page.CalendarId, booking, ct).ConfigureAwait(false))
            {
                if (each.Customer != customer)
                {
                    each.Customer = customer;
                    each.CustomerEndedAt = customer ? null : clock.Now();
                }
            }

            audit.Record(
                customer ? BookingAuditActions.CustomerMarked : BookingAuditActions.CustomerEnded,
                BookingAuditActions.BookingResourceType,
                bookingId.ToString(),
                null,
                null,
                await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Removes a guest's data now, current customer or not.</summary>
    /// <param name="allOfGuest">Also the other bookings with the same email address in the calendar.</param>
    public Task DeleteAsync(Guid actorId, Guid pageId, Guid bookingId, bool allOfGuest, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            await pages.FenceAsync(actorId, pageId, ct).ConfigureAwait(false);
            var (page, _, calendar) = await pages.LoadAsync(actorId, pageId, forUpdate: false, ct).ConfigureAwait(false);
            var booking = await FindAsync(pageId, bookingId, ct).ConfigureAwait(false);
            var removed = allOfGuest ? await SameGuestAsync(page.CalendarId, booking, ct).ConfigureAwait(false) : [booking];
            await RemoveAsync(removed, ct).ConfigureAwait(false);
            if (removed.Any(b => b.Answers.Items.Any(a => a.Files is { Count: > 0 })))
            {
                files.CleanUpSoon();
            }

            foreach (var each in removed.Where(b => b is { IsRemote: true, RemoteLinkId: not null, CancelledAt: null }))
            {
                remote.Delete(each);
            }

            var subject = await CalendarAudit.BillingSubjectAsync(db, calendar, ct).ConfigureAwait(false);
            foreach (var each in removed)
            {
                audit.Record(BookingAuditActions.GuestDataDeleted, BookingAuditActions.BookingResourceType, each.Id.ToString(), null, null, subject);
                await erasures.RecordAsync(ErasureKinds.Booking, each.Id, ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            foreach (var freed in removed.Where(b => b is { Registration: true, EventId: not null, CancelledAt: null, Status: BookingStatus.Confirmed }).GroupBy(b => b.PageId))
            {
                var of = freed.Key == page.Id ? page : await db.BookingPages.AsNoTracking().SingleAsync(p => p.Id == freed.Key, ct).ConfigureAwait(false);
                await seats.PromoteAsync(of, freed.Select(b => b.EventId!.Value), ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>
    /// Removes the data of a guest that was deleted before and came back with a restored backup. An event in a remote
    /// calendar is not touched: the backup did not bring it back. False when the booking does not exist.
    /// </summary>
    public Task<bool> EraseAsync(Guid bookingId, CancellationToken cancellationToken = default) =>
        db.InTransactionAsync(async ct =>
        {
            if (await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId, ct).ConfigureAwait(false) is not { } booking)
            {
                return false;
            }

            await RemoveAsync([booking], ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Deletes everything that is due. Works in small transactions and can run any number of times.</summary>
    public async Task CleanUpAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.Now();
        var ipCutoff = now - Duration.FromDays(options.Value.IpDays);
        await db.Bookings.Where(b => b.ClientIp != null && b.CreatedAt < ipCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.ClientIp, (string?)null), cancellationToken).ConfigureAwait(false);

        foreach (var days in await db.BookingPages.Select(p => p.GuestDataDays).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            var cutoff = now - Duration.FromDays(days);
            while (await db.InTransactionAsync(ct => RemoveDueAsync(days, cutoff, ct), cancellationToken).ConfigureAwait(false) == BatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        // Last: an unreachable storage must not keep the rest.
        await files.CleanUpAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> RemoveDueAsync(int days, Instant cutoff, CancellationToken cancellationToken)
    {
        var due = await db.Bookings
            .Where(b => !b.Customer && b.EndUtc < cutoff && (b.CustomerEndedAt == null || b.CustomerEndedAt < cutoff)
                && db.BookingPages.Any(p => p.Id == b.PageId && p.GuestDataDays == days))
            .OrderBy(b => b.Id).Take(BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        await RemoveAsync(due, cancellationToken, cutoff).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return due.Count;
    }

    /// <param name="endedBefore">Keeps bookings whose event was moved and ends later; they take over its time.</param>
    private async Task RemoveAsync(IReadOnlyList<Booking> bookings, CancellationToken cancellationToken, Instant? endedBefore = null)
    {
        var ids = bookings.Where(b => b.EventId is not null).Select(b => b.EventId!.Value).ToList();
        var byId = (await events.WithExceptionsForLifecycleAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);
        foreach (var booking in bookings)
        {
            var ev = booking.EventId is { } id ? byId.GetValueOrDefault(id) : null;
            if (endedBefore is { } limit && CurrentTime(booking, ev) is { } time && time.End >= limit)
            {
                (booking.StartUtc, booking.EndUtc) = time;
                continue;
            }

            if (ev is not null && !booking.Registration)
            {
                await bookingEvents.RemoveGuestAsync(ev, booking, cancellationToken).ConfigureAwait(false);
            }

            db.Bookings.Remove(booking);
        }
    }

    /// <summary>When the booking's event takes place now; null when it does not (any more).</summary>
    internal static (Instant Start, Instant End)? CurrentTime(Booking booking, Core.Events.Event? ev) =>
        booking.Registration
            ? Registrations.DateOf(booking, ev) is { Cancelled: false } date ? (date.Start, date.End) : null
            : ev is { IsDeleted: false } ? (ev.StartUtc, ev.EndUtc) : null;

    private async Task<Booking> FindAsync(Guid pageId, Guid bookingId, CancellationToken cancellationToken) =>
        await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId && b.PageId == pageId, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.BookingNotFound();

    private async Task<IReadOnlyList<Booking>> SameGuestAsync(Guid calendarId, Booking booking, CancellationToken cancellationToken) =>
        booking.Email is null ? [booking] : await OfGuest(db, calendarId, booking.Email).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The bookings with an email address (in any case) on all pages of a calendar.</summary>
    internal static IQueryable<Booking> OfGuest(IAppDbContext db, Guid calendarId, string email)
    {
#pragma warning disable CA1304, CA1308, CA1311, CA1862 // Runs in the database, as lower(email).
        var lower = email.ToLowerInvariant();
        return db.Bookings.Where(b => b.Email != null && b.Email.ToLower() == lower && db.BookingPages.Any(p => p.Id == b.PageId && p.CalendarId == calendarId));
#pragma warning restore CA1304, CA1308, CA1311, CA1862
    }
}

/// <summary>What a booking writes into its event, and how that is taken out again.</summary>
public sealed class BookingEvents(EventWriter writer, IAuditStore history, IClock clock)
{
    /// <summary>The page's title; with the guest's name here only when the page says so, as every reader of the calendar sees it, feeds and share links included.</summary>
    public static string Title(BookingPage page, string name, bool withName)
    {
        ArgumentNullException.ThrowIfNull(page);
        var title = withName ? $"{page.Title}: {name}" : page.Title;
        return title.Length > Core.Events.Event.TitleMaxLength ? title[..Core.Events.Event.TitleMaxLength] : title;
    }

    public static string? Description(BookingAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var text = string.Join("\n\n", answers.Items.Select(a => $"{a.Label}: {(a.Address is null ? string.Empty : "\n")}{(a.Type == BookingFieldType.Checkbox ? (a.Text == "true" ? "✓" : "–") : a.Text)}"));
        return text.Length == 0 ? null : text.Length > Core.Events.Event.DescriptionMaxLength ? text[..Core.Events.Event.DescriptionMaxLength] : text;
    }

    /// <summary>
    /// Takes the guest out of the (tracked) event and its exceptions: the name out of the title, and the whole
    /// description when it holds the name or an answer, since notes among them are about the guest too.
    /// Its older versions and what its history says about its content go as well: they may hold the guest even if the
    /// event no longer does.
    /// </summary>
    public async Task RemoveGuestAsync(Core.Events.Event ev, Booking booking, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(booking);
        var before = (ev.Title, ev.Description);
        ev.Title = WithoutName(ev.Title, booking.Name);
        ev.Description = HoldsGuest(ev.Description, booking) ? null : ev.Description;
        var changed = before != (ev.Title, ev.Description);
        foreach (var exception in ev.Exceptions)
        {
            var own = (exception.Title, exception.Description);
            exception.Title = exception.Title is null ? null : WithoutName(exception.Title, booking.Name);
            exception.Description = HoldsGuest(exception.Description, booking) ? null : exception.Description;
            changed |= own != (exception.Title, exception.Description);
        }

        if (changed)
        {
            ev.UpdatedAt = clock.Now();
            writer.Synced(ev);
        }

        await writer.ForgetHistoryAsync(ev, cancellationToken).ConfigureAwait(false);
        await history.ForgetEventContentAsync(ev.Id, cancellationToken).ConfigureAwait(false);
    }

    private static string WithoutName(string title, string name)
    {
        var at = title.LastIndexOf(name, StringComparison.OrdinalIgnoreCase);
        if (at < 0 || name.Length == 0 || (at > 0 && char.IsLetterOrDigit(title[at - 1])) || (at + name.Length < title.Length && char.IsLetterOrDigit(title[at + name.Length])))
        {
            return title; // not there, or only as part of another word
        }

        var rest = title.Remove(at, name.Length).Trim().TrimEnd(':').Trim();
        return rest.Length > 0 ? rest : "–";
    }

    private static bool HoldsGuest(string? description, Booking booking) =>
        description is { Length: > 0 }
        && (description.Contains(booking.Name, StringComparison.OrdinalIgnoreCase)
            || booking.Answers.Items.Any(a => a.Type != BookingFieldType.Checkbox && a.Text.Length > 0 && description.Contains(a.Text, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>No parameters: every run looks for what is due.</summary>
public sealed record BookingRetention;

public sealed class BookingRetentionJobHandler(BookingGuestData guests) : JobHandler<BookingRetention>
{
    public const string JobType = "booking.retention";

    public override string Type => JobType;

    protected override Task HandleAsync(BookingRetention payload, JobContext context, CancellationToken cancellationToken) => guests.CleanUpAsync(cancellationToken);
}
