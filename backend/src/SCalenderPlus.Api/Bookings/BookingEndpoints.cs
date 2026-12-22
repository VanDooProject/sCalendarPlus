using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Api.Auth;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.Branding;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Email;

namespace SCalenderPlus.Api.Bookings;

/// <summary>
/// Appointment booking (docs/architecture/booking.md): <c>/api/v1/booking-pages</c> for managers of a calendar and the
/// anonymous <c>/api/v1/public/…</c> for guests, rate limited per client address. Rules live in
/// <see cref="BookingPageService"/> and <see cref="BookingService"/>.
/// </summary>
internal static class BookingEndpoints
{
    public const string Tag = "Booking";
    private const int UploadLimit = (BookingFileOptions.MegabytesLimit + 1) * 1024 * 1024;
    private const string ETagSource = "GET /api/v1/booking-pages/{id}";

    public static RouteGroupBuilder MapBookingEndpoints(this RouteGroupBuilder v1)
    {
        var pages = v1.MapGroup("/booking-pages").WithTags(Tag);
        pages.MapGet(string.Empty, ListAsync).WithName("ListBookingPages")
            .WithSummary("Booking pages of the calendars I manage (not paged; at most 50 per calendar)")
            .WithDescription("With calendarId only that calendar's pages (empty when I don't manage it).");
        pages.MapGet("/remote-calendars", RemoteCalendarsAsync).WithName("ListBookingRemoteCalendars")
            .WithSummary("Remote calendars that can hold appointments: mine, connected for live access")
            .WithDescription("With pageId also the one that page uses, even if another manager connected it.");
        pages.MapPost(string.Empty, CreateAsync).WithName("CreateBookingPage").RequireVerifiedEmail()
            .WithSummary("Create a public booking page for a calendar (manage)")
            .WithDescription("Free times are the opening hours minus the busy events of the calendar and of busyCalendarIds, with bufferBeforeMinutes and bufferAfterMinutes free around each. busyCalendarIds must be calendars you see; they count as long as you see them. A slug that is taken: 400 with errors.slug. More than 50 pages: 409 conflict. Below manage: 403; no level: 404. Frozen calendars: 409 calendar_frozen.");
        pages.MapGet("/{id:guid}", GetAsync).WithName("GetBookingPage")
            .WithSummary("A booking page of a calendar I manage (with ETag)");
        pages.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateBookingPage").RequireVerifiedEmail()
            .WithSummary("Replace the settings of a booking page (manage, requires If-Match)")
            .WithDescription("A full replace: members left out get their default (slug: unchanged). Existing appointments keep their time and buffers. Frozen calendars: 409 calendar_frozen. If-Match: the ETag of GET /booking-pages/{id} (or *); stale: 412.");
        pages.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteBookingPage")
            .WithSummary("Delete a booking page with the guests' answers (manage, requires If-Match)")
            .WithDescription("The events stay in the calendar without the guests' names and answers; the guests' appointment links stop working.");
        pages.MapGet("/{id:guid}/bookings", BookingsAsync).WithName("ListBookings")
            .WithSummary("Appointments of a booking page with the answers, newest first (manage, cursor-paginated)")
            .WithDescription("start and end follow the event when it was moved in the calendar; an appointment whose event was deleted is cancelled. limit: 1–200 (default 50); cursor: nextCursor of the previous page. date: only registrations of this date of an event page (key).");
        pages.MapPost("/{id:guid}/bookings/{bookingId:guid}/cancel", CancelByHostAsync).WithName("CancelBooking")
            .WithSummary("Cancel an appointment (manage)")
            .WithDescription("Deletes the event, so the time is free again (a registration only frees its place), and mails the guest when the instance sends email. Cancelling again changes nothing. Already started: 409 conflict.");

        pages.MapGet("/{id:guid}/dates", DatesAsync).WithName("ListBookingDates")
            .WithSummary("Linked events of an event page and their dates with the numbers of guests (manage)")
            .WithDescription("Every occurrence of a series within the page's maxDaysAhead is a date; past dates only with registrations. At most 200 dates. Pages for appointments: 404.");
        pages.MapPut("/{id:guid}/events/{eventId:guid}", LinkEventAsync).WithName("LinkBookingEvent").RequireVerifiedEmail()
            .WithSummary("Let guests register for an event, or change its maximum (manage)")
            .WithDescription("The event must be in the page's calendar and have times: 400 otherwise. An event belongs to one page: 409 conflict. A higher maximum moves the waiting list up (pages without approval).");
        pages.MapDelete("/{id:guid}/events/{eventId:guid}", UnlinkEventAsync).WithName("UnlinkBookingEvent")
            .WithSummary("End registration for an event (manage)")
            .WithDescription("Existing registrations stay.");
        pages.MapPost("/{id:guid}/dates/cancel", CancelDateAsync).WithName("CancelBookingDate")
            .WithSummary("Cancel a date: tell its guests and delete the event or occurrence (manage)")
            .WithDescription("Cancels all registrations of the date and mails the guests when the instance sends email. Already started: 409 conflict.");
        pages.MapPost("/{id:guid}/bookings/{bookingId:guid}/approve", ApproveAsync).WithName("ApproveBooking")
            .WithSummary("Give a waiting or declined guest a place (manage)")
            .WithDescription("Mails the guest when the instance sends email. The date is full, or the registration is confirmed or cancelled already: 409 conflict.");
        pages.MapPost("/{id:guid}/bookings/{bookingId:guid}/decline", DeclineAsync).WithName("DeclineBooking")
            .WithSummary("Decline a waiting guest (manage)")
            .WithDescription("Mails the guest when the instance sends email. Not waiting any more: 409 conflict; cancel confirmed registrations instead.");

        v1.MapGet("/events/{id:guid}/registrations", EventRegistrationsAsync).WithTags(Tag).WithName("GetEventRegistrations")
            .WithSummary("Guests who registered for an event through a booking page (read)")
            .WithDescription("Numbers for everyone who sees the event's details; names for managers of the calendar, and for all readers when the page says so (nameInEvent). Series: with recurrenceId of the occurrence.");

        pages.MapPut("/{id:guid}/bookings/{bookingId:guid}/customer", SetCustomerAsync).WithName("SetBookingCustomer")
            .WithSummary("Mark a guest as a current customer, or end that (manage)")
            .WithDescription("Data of current customers is not deleted by age; when it ends, the page's guestDataDays count from now. Applies to all bookings with the same email address in the calendar, and later ones take it over.");
        pages.MapDelete("/{id:guid}/bookings/{bookingId:guid}", DeleteGuestAsync).WithName("DeleteBooking")
            .WithSummary("Delete a guest's data at once (manage)")
            .WithDescription("Deletes the booking with name, email and answers and takes them out of the event, which stays; the guest's link stops working. allOfGuest=true: also the other bookings with the same email address in the calendar.");

        pages.MapGet("/{id:guid}/bookings/{bookingId:guid}/files/{fileId:guid}", FileAsync).WithName("DownloadBookingFile")
            .WithSummary("Download a file a guest uploaded (manage)")
            .WithDescription("Deleted by age, or unknown: 404 not_found. The file storage does not answer: 503 service_unavailable. Files are not scanned for malware.")
            .Produces<Stream>(StatusCodes.Status200OK, "application/octet-stream");

        var open = v1.MapGroup("/public").WithTags(Tag).AllowAnonymous();
        open.MapGet("/booking-pages/{slug}", PublicPageAsync).WithName("GetPublicBookingPage").RequireRateLimiting(RateLimitingSetup.BookingRead)
            .WithSummary("A booking page for guests (no sign-in)")
            .WithDescription("404 for unknown and inactive pages alike.");
        open.MapGet("/booking-pages/{slug}/slots", SlotsAsync).WithName("ListBookingSlots").RequireRateLimiting(RateLimitingSetup.BookingRead)
            .WithSummary("Free times from … to (dates in the page's zone, inclusive, at most 42 days; no sign-in)")
            .WithDescription("Remote-only pages ask the remote calendar each time: 503 service_unavailable while it does not answer or is disconnected.");
        open.MapGet("/booking-pages/{slug}/dates", PublicDatesAsync).WithName("ListPublicBookingDates").RequireRateLimiting(RateLimitingSetup.BookingRead)
            .WithSummary("Coming dates of an event page (no sign-in)")
            .WithDescription("Empty for appointment pages. Full and closed dates are listed with their state.");
        open.MapPost("/booking-pages/{slug}/bookings", BookAsync).WithName("CreateBooking").RequireRateLimiting(RateLimitingSetup.BookingCreate)
            .WithSummary("Book a free time, or register for a date (no sign-in)")
            .WithDescription("Appointment pages take start, event pages date. A registration can be confirmed, pending (the host approves guests) or waitlisted; a date that is full or closed: 409 conflict, unknown: 404. Invalid answers: 400 validation_failed with errors by name and answers.{key} (addresses: answers.{key}.{part}). The time is not (or no longer) free: 409 conflict. Too many appointments from one network address within 24 hours: 429 rate_limited. A remote-only page whose calendar does not answer: 503 service_unavailable, nothing is booked. The response has the link to view and cancel the appointment, also when no mail is sent.");
        open.MapPost("/booking-pages/{slug}/files", UploadAsync).WithName("UploadBookingFile").RequireRateLimiting(RateLimitingSetup.BookingUpload)
            .DisableAntiforgery() // like every request: the CSRF header
            .WithMetadata(new RequestSizeLimitAttribute(UploadLimit))
            .WithFormOptions(bufferBodyLengthLimit: UploadLimit, memoryBufferThreshold: UploadLimit, multipartBodyLengthLimit: UploadLimit) // never written to disk
            .WithSummary("Upload a file for a form field before booking (no sign-in)")
            .WithDescription("PDF, JPEG, PNG or WebP, told by the content. The answer to the field is a list of the returned tokens; one that is not used within two hours is deleted. Unknown field, too large or another type: 400 validation_failed with errors.field or errors.file. Too many: 429 rate_limited. The file storage does not answer: 503 service_unavailable.");
        open.MapPost("/bookings/lookup", LookupAsync).WithName("LookupBooking").RequireRateLimiting(RateLimitingSetup.BookingRead)
            .WithSummary("The appointment of a link's token (no sign-in)")
            .WithDescription("The token goes in the body (never the URL: access logs). Unknown: 400 token_invalid.");
        open.MapPost("/bookings/cancel", CancelByGuestAsync).WithName("CancelBookingAsGuest").RequireRateLimiting(RateLimitingSetup.BookingRead)
            .WithSummary("Cancel the appointment of a link's token (no sign-in)")
            .WithDescription("Cancelling again changes nothing. Already started: 409 conflict. Unknown token: 400 token_invalid.");
        return pages;
    }

    private static async Task<Ok<BookingPageListResponse>> ListAsync([FromQuery] Guid? calendarId, ClaimsPrincipal principal, BookingPageService pages, BookingEmails links, CancellationToken cancellationToken)
    {
        var items = await pages.ListAsync(principal.UserId(), calendarId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new BookingPageListResponse([.. items.Select(p => BookingPageResponse.From(p, links))]));
    }

    private static async Task<Ok<BookingRemoteCalendarListResponse>> RemoteCalendarsAsync([FromQuery] Guid? pageId, ClaimsPrincipal principal, BookingPageService pages, CancellationToken cancellationToken)
    {
        var items = await pages.RemoteCalendarsAsync(principal.UserId(), pageId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new BookingRemoteCalendarListResponse([.. items.Select(c => new BookingRemoteCalendarResponse(c.LinkId, c.Name, c.Account, c.NeedsReconnect))]));
    }

    private static async Task<Created<BookingPageResponse>> CreateAsync(CreateBookingPageRequest request, ClaimsPrincipal principal, BookingPageService pages, BookingEmails links, HttpResponse response, CancellationToken cancellationToken)
    {
        var page = BookingPageResponse.From(await pages.CreateAsync(principal.UserId(), request.CalendarId, request.ParseCreate(), cancellationToken).ConfigureAwait(false), links);
        response.Headers.ETag = ETags.Of(page);
        return TypedResults.Created($"{ApiV1.BasePath}/booking-pages/{page.Id}", page);
    }

    private static async Task<Ok<BookingPageResponse>> GetAsync(Guid id, ClaimsPrincipal principal, BookingPageService pages, BookingEmails links, HttpResponse response, CancellationToken cancellationToken)
    {
        var page = BookingPageResponse.From(await pages.GetAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false), links);
        response.Headers.ETag = ETags.Of(page);
        return TypedResults.Ok(page);
    }

    private static async Task<Ok<BookingPageResponse>> UpdateAsync(
        Guid id,
        SaveBookingPageRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        ClaimsPrincipal principal,
        BookingPageService pages,
        BookingEmails links,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var view = await pages.UpdateAsync(
            principal.UserId(),
            id,
            request.Parse(),
            current => ETags.Require(ifMatch, ETags.Of(BookingPageResponse.From(current, links)), ETagSource),
            cancellationToken).ConfigureAwait(false);
        var page = BookingPageResponse.From(view, links);
        response.Headers.ETag = ETags.Of(page);
        return TypedResults.Ok(page);
    }

    private static async Task<NoContent> DeleteAsync(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, ClaimsPrincipal principal, BookingPageService pages, BookingEmails links, CancellationToken cancellationToken)
    {
        await pages.DeleteAsync(
            principal.UserId(),
            id,
            current => ETags.Require(ifMatch, ETags.Of(BookingPageResponse.From(current, links)), ETagSource),
            cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<BookingListResponse>> BookingsAsync(Guid id, [FromQuery] int? limit, [FromQuery] string? cursor, [FromQuery] string? date, ClaimsPrincipal principal, BookingService bookings, CancellationToken cancellationToken)
    {
        var page = await bookings.ListAsync(principal.UserId(), id, PageRequest.Parse(limit, cursor), date, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new BookingListResponse([.. page.Items.Select(BookingResponse.From)], page.NextCursor));
    }

    private static async Task<Ok<BookingResponse>> CancelByHostAsync(Guid id, Guid bookingId, ClaimsPrincipal principal, BookingService bookings, CancellationToken cancellationToken) =>
        TypedResults.Ok(BookingResponse.From(await bookings.CancelByHostAsync(principal.UserId(), id, bookingId, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<BookingDatesResponse>> DatesAsync(Guid id, ClaimsPrincipal principal, RegistrationService registrations, BookingEmails links, CancellationToken cancellationToken) =>
        TypedResults.Ok(BookingDatesResponse.From(await registrations.ListAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false), links));

    private static async Task<Ok<BookingDatesResponse>> LinkEventAsync(Guid id, Guid eventId, LinkBookingEventRequest request, ClaimsPrincipal principal, RegistrationService registrations, BookingEmails links, CancellationToken cancellationToken) =>
        TypedResults.Ok(BookingDatesResponse.From(await registrations.LinkAsync(principal.UserId(), id, eventId, request.MaxAttendees, cancellationToken).ConfigureAwait(false), links));

    private static async Task<NoContent> UnlinkEventAsync(Guid id, Guid eventId, ClaimsPrincipal principal, RegistrationService registrations, CancellationToken cancellationToken)
    {
        await registrations.UnlinkAsync(principal.UserId(), id, eventId, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> CancelDateAsync(Guid id, CancelBookingDateRequest request, ClaimsPrincipal principal, RegistrationService registrations, CancellationToken cancellationToken)
    {
        await registrations.CancelDateAsync(principal.UserId(), id, request.Date, request.Message, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<BookingResponse>> ApproveAsync(Guid id, Guid bookingId, DecideBookingRequest request, ClaimsPrincipal principal, RegistrationService registrations, CancellationToken cancellationToken) =>
        TypedResults.Ok(BookingResponse.From(await registrations.DecideAsync(principal.UserId(), id, bookingId, approve: true, request.Message, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<BookingResponse>> DeclineAsync(Guid id, Guid bookingId, DecideBookingRequest request, ClaimsPrincipal principal, RegistrationService registrations, CancellationToken cancellationToken) =>
        TypedResults.Ok(BookingResponse.From(await registrations.DecideAsync(principal.UserId(), id, bookingId, approve: false, request.Message, cancellationToken).ConfigureAwait(false)));

    private static async Task<Ok<EventRegistrationsResponse>> EventRegistrationsAsync(Guid id, [FromQuery] string? recurrenceId, ClaimsPrincipal principal, RegistrationService registrations, BookingEmails links, CancellationToken cancellationToken)
    {
        var found = await registrations.OfEventAsync(principal.UserId(), id, recurrenceId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new EventRegistrationsResponse(found.Page?.Id, found.CanManage, found.Date is { } date ? BookingDateResponse.From(date, found.Page!, links) : null, found.Names));
    }

    private static async Task<Ok<PublicBookingDatesResponse>> PublicDatesAsync(string slug, RegistrationService registrations, CancellationToken cancellationToken) =>
        TypedResults.Ok(PublicBookingDatesResponse.From(await registrations.PublicDatesAsync(slug, cancellationToken).ConfigureAwait(false)));

    private static async Task<NoContent> SetCustomerAsync(Guid id, Guid bookingId, SetBookingCustomerRequest request, ClaimsPrincipal principal, BookingGuestData guests, CancellationToken cancellationToken)
    {
        await guests.SetCustomerAsync(principal.UserId(), id, bookingId, request.Customer, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> DeleteGuestAsync(Guid id, Guid bookingId, [FromQuery] bool? allOfGuest, ClaimsPrincipal principal, BookingGuestData guests, CancellationToken cancellationToken)
    {
        await guests.DeleteAsync(principal.UserId(), id, bookingId, allOfGuest ?? false, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<PublicBookingPageResponse>> PublicPageAsync(string slug, BookingService bookings, BookingFiles files, PageBranding branding, IOptions<BookingPrivacyOptions> privacy, IClock clock, CancellationToken cancellationToken)
    {
        var page = await bookings.PublicPageAsync(slug, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(PublicBookingPageResponse.From(page, files, await branding.OfAsync(page, cancellationToken).ConfigureAwait(false), privacy.Value.IpDays, clock.GetCurrentInstant()));
    }

    private static async Task<Ok<BookingSlotsResponse>> SlotsAsync(string slug, [FromQuery] string? from, [FromQuery] string? to, BookingService bookings, CancellationToken cancellationToken)
    {
        var (page, slots) = await bookings.SlotsAsync(slug, BookingInput.Date(from, "from"), BookingInput.Date(to, "to"), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new BookingSlotsResponse(page.TimeZone, [.. slots.Select(s => new BookingSlotResponse(s.Start.ToDateTimeOffset(), s.End.ToDateTimeOffset()))]));
    }

    private static async Task<Created<CreatedBookingResponse>> BookAsync(string slug, CreateBookingRequest request, HttpContext http, BookingService bookings, RegistrationService registrations, PageBranding branding, IOptions<EmailOptions> email, IClock clock, CancellationToken cancellationToken)
    {
        if (request.Start is null == request.Date is null)
        {
            throw Validation.Failed("start", "Give the start of a free time, or the date of an event.");
        }

        var booking = new NewBooking(
            Instant.FromDateTimeOffset(request.Start ?? default),
            request.Name,
            request.Answers ?? new Dictionary<string, System.Text.Json.JsonElement>(),
            request.Locale,
            request.TimeZone,
            http.Connection.RemoteIpAddress is { } ip ? RateLimitingSetup.ClientKey(ip) : null);
        var created = request.Date is { } date
            ? await registrations.RegisterAsync(slug, date, booking, cancellationToken).ConfigureAwait(false)
            : await bookings.BookAsync(slug, booking, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created(
            (string?)null,
            new CreatedBookingResponse(await GuestAsync(created.View, branding, clock, cancellationToken).ConfigureAwait(false), created.Token, created.Link.AbsoluteUri, email.Value.Enabled && created.View.Booking.Email is not null));
    }

    private static async Task<Ok<UploadedBookingFileResponse>> UploadAsync(string slug, [FromForm] string field, IFormFile file, BookingService bookings, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        await file.CopyToAsync(content, cancellationToken).ConfigureAwait(false);
        var uploaded = await bookings.UploadAsync(slug, field, file.FileName, content.ToArray(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new UploadedBookingFileResponse(uploaded.Token, uploaded.Name, uploaded.Size));
    }

    /// <summary>Always as an attachment, so nothing a guest uploaded is shown on our own origin.</summary>
    private static async Task<FileContentHttpResult> FileAsync(Guid id, Guid bookingId, Guid fileId, ClaimsPrincipal principal, BookingService bookings, HttpResponse response, CancellationToken cancellationToken)
    {
        var file = await bookings.FileAsync(principal.UserId(), id, bookingId, fileId, cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        return TypedResults.File(file.Content, file.ContentType, file.Name);
    }

    private static async Task<Ok<GuestBookingResponse>> LookupAsync(BookingTokenRequest request, BookingService bookings, PageBranding branding, IClock clock, CancellationToken cancellationToken) =>
        TypedResults.Ok(await GuestAsync(await bookings.LookupAsync(request.Token, cancellationToken).ConfigureAwait(false), branding, clock, cancellationToken).ConfigureAwait(false));

    private static async Task<Ok<GuestBookingResponse>> CancelByGuestAsync(BookingTokenRequest request, BookingService bookings, PageBranding branding, IClock clock, CancellationToken cancellationToken) =>
        TypedResults.Ok(await GuestAsync(await bookings.CancelByGuestAsync(request.Token, cancellationToken).ConfigureAwait(false), branding, clock, cancellationToken).ConfigureAwait(false));

    private static async Task<GuestBookingResponse> GuestAsync(BookingView view, PageBranding branding, IClock clock, CancellationToken cancellationToken) =>
        GuestBookingResponse.From(view, await branding.OfAsync(view.Page, cancellationToken).ConfigureAwait(false), clock.GetCurrentInstant());
}
