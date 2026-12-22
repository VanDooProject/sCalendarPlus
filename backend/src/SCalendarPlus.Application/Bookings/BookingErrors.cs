using SCalendarPlus.Application.Common;
using SCalendarPlus.Application.Errors;

namespace SCalendarPlus.Application.Bookings;

/// <summary>Problems of the booking use cases.</summary>
public static class BookingErrors
{
    /// <summary>Unknown page, or (public) an inactive one: indistinguishable.</summary>
    public static AppException PageNotFound() => new(ErrorCodes.NotFound, "Booking page not found.");

    public static AppException BookingNotFound() => new(ErrorCodes.NotFound, "Booking not found.");

    /// <summary><c>409 conflict</c>: someone else was faster, or the calendar changed.</summary>
    public static AppException SlotTaken() => new(ErrorCodes.Conflict, "This time is no longer available. Pick another one.");

    /// <summary><c>503</c>: the page's remote calendar gives no answer or is disconnected; guests don't learn which.</summary>
    public static AppException RemoteUnavailable() => new(ErrorCodes.ServiceUnavailable, "The calendar cannot be reached at the moment. Try again later.");

    /// <summary><c>409 conflict</c>: we have no access to the event any more.</summary>
    public static AppException RemoteDisconnected() => new(ErrorCodes.Conflict, "This appointment can no longer be cancelled online. Contact the host.");

    public static AppException AlreadyStarted() => new(ErrorCodes.Conflict, "The appointment has already started and can no longer be cancelled.");

    /// <summary><c>429 rate_limited</c>: <see cref="BookingPrivacyOptions.MaxPerIpPerDay"/>.</summary>
    public static AppException TooManyBookings() => new(ErrorCodes.RateLimited, "Too many appointments were booked from this connection today. Try again tomorrow or contact the host.");

    /// <summary><c>429 rate_limited</c>: <see cref="BookingFileOptions.MaxPendingPerPage"/>.</summary>
    public static AppException TooManyFiles() => new(ErrorCodes.RateLimited, "Too many files are being uploaded to this page. Try again later.");

    public static AppException FileNotFound() => new(ErrorCodes.NotFound, "File not found.");

    /// <summary><c>503</c>: the file storage gives no answer.</summary>
    public static AppException FilesUnavailable() => new(ErrorCodes.ServiceUnavailable, "Files cannot be stored or read at the moment. Try again later.");

    /// <summary><c>409 conflict</c>: the last place went, or registration ended meanwhile.</summary>
    public static AppException DateNotOpen(bool full) =>
        new(ErrorCodes.Conflict, full ? "This date is fully booked." : "Registration for this date is closed.");

    /// <summary><c>409 conflict</c>: approving would exceed the maximum.</summary>
    public static AppException DateFull() => new(ErrorCodes.Conflict, "All places of this date are taken. Raise the maximum or cancel another registration first.");

    /// <summary><c>409 conflict</c>: cancelled, declined or decided meanwhile.</summary>
    public static AppException NotWaiting() => new(ErrorCodes.Conflict, "This registration no longer waits for a decision.");

    public static AppException DateNotFound() => new(ErrorCodes.NotFound, "This date is not on the booking page.");

    public static AppException EventLinkedElsewhere() => new(ErrorCodes.Conflict, "Guests can already register for this event on another booking page.");

    public static AppException TooManyPages() =>
        new(ErrorCodes.Conflict, $"A calendar can have at most {Core.Bookings.BookingPage.MaxPagesPerCalendar} booking pages.");

    public static AppException Changed() =>
        new(ErrorCodes.PreconditionFailed, "The booking page was changed meanwhile. Reload it and try again.");

    public static AppException TokenInvalid() => new(ErrorCodes.TokenInvalid, "This appointment link is not valid.");

    /// <summary><c>400 validation_failed</c> with several fields at once.</summary>
    public static AppException Invalid(IReadOnlyDictionary<string, string> errors) =>
        new(ErrorCodes.ValidationFailed, "Some answers are missing or invalid.", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [Validation.ErrorsMember] = errors.ToDictionary(e => e.Key, e => new[] { e.Value }, StringComparer.Ordinal),
        });
}

/// <summary>Audit actions of booking pages and bookings (the subject is the calendar's billing subject). Guests' answers are not recorded.</summary>
public static class BookingAuditActions
{
    public const string PageResourceType = "booking_page";
    public const string BookingResourceType = "booking";

    public const string PageCreated = "booking_page.created";
    public const string PageUpdated = "booking_page.updated";
    public const string PageDeleted = "booking_page.deleted";
    public const string PageTakenDown = "booking_page.taken_down";
    public const string Booked = "booking.created";
    public const string Cancelled = "booking.cancelled";
    public const string Approved = "booking.approved";
    public const string Declined = "booking.declined";
    public const string EventLinked = "booking_page.event_linked";
    public const string EventUnlinked = "booking_page.event_unlinked";
    public const string CustomerMarked = "booking.customer_marked";
    public const string CustomerEnded = "booking.customer_ended";
    public const string GuestDataDeleted = "booking.guest_data_deleted";
}
