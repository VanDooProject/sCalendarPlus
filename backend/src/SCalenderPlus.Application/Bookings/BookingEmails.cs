using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Application.Bookings;

/// <summary>
/// Mails to guests (en, de) and the links of booking pages. With email turned off nothing is sent; the guest gets
/// the appointment link on the confirmation screen either way.
/// </summary>
public sealed class BookingEmails(IOptions<AppOptions> options, IOptions<BrandOptions> brand)
{
    /// <summary>Web app route of the guest's appointment; the token in the query is masked in access logs.</summary>
    public const string AppointmentPath = "appointment";
    public const string PagePath = "book";

    public Uri PageLink(string slug) => new(BaseUrl, $"{PagePath}/{slug}");

    public Uri EmbedLink(string slug) => new(BaseUrl, $"embed/{PagePath}/{slug}");

    public Uri EmbedScript => new(BaseUrl, "embed.js");

    public Uri AppointmentLink(string token) => new(BaseUrl, $"{AppointmentPath}?token={Uri.EscapeDataString(token)}");

    private BrandOptions Brand => brand.Value;

    private Uri BaseUrl => new(options.Value.PublicBaseUrl.TrimEnd('/') + "/");

    public EmailMessage Confirmation(BookingPage page, Booking booking, string token)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var german = IsGerman(booking);
        var title = page.TitleIn(booking.Locale);
        var location = page.LocationIn(booking.Locale);
        var where = location is null ? null : german ? $"Ort: {location}" : $"Where: {location}";
        var template = german
            ? new EmailTemplate(
                Brand,
                $"Termin bestätigt: {title}",
                [.. new[] { $"Hallo {booking.Name},", "dein Termin ist gebucht.", $"Wann: {When(booking)}", where, "Über den folgenden Link kannst du den Termin ansehen oder absagen." }.OfType<string>()],
                new EmailAction("Termin ansehen", AppointmentLink(token)))
            : new EmailTemplate(
                Brand,
                $"Appointment confirmed: {title}",
                [.. new[] { $"Hi {booking.Name},", "your appointment is booked.", $"When: {When(booking)}", where, "Use the following link to view or cancel it." }.OfType<string>()],
                new EmailAction("View appointment", AppointmentLink(token)));
        return template.Render(booking.Email!);
    }

    public EmailMessage Cancellation(BookingPage page, Booking booking)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var title = page.TitleIn(booking.Locale);
        var template = IsGerman(booking)
            ? new EmailTemplate(Brand, $"Termin abgesagt: {title}", [$"Hallo {booking.Name},", $"dein Termin am {When(booking)} wurde abgesagt."], new EmailAction("Neuen Termin buchen", PageLink(page.Slug)))
            : new EmailTemplate(Brand, $"Appointment cancelled: {title}", [$"Hi {booking.Name},", $"your appointment on {When(booking)} was cancelled."], new EmailAction("Book another time", PageLink(page.Slug)));
        return template.Render(booking.Email!);
    }

    /// <summary>Answers a registration for an event: its state now and the link where the guest can follow it.</summary>
    public EmailMessage Registered(BookingPage page, Booking booking, string token)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var german = IsGerman(booking);
        var (subject, text) = (booking.Status, german) switch
        {
            (BookingStatus.Pending, true) => ("Anmeldung eingegangen", "deine Anmeldung ist eingegangen. Der Veranstalter entscheidet noch darüber, der Platz ist also noch nicht sicher."),
            (BookingStatus.Pending, false) => ("Registration received", "your registration was received. The host still has to approve it, so your place is not certain yet."),
            (BookingStatus.Waitlisted, true) => ("Auf der Warteliste", "alle Plätze sind vergeben. Du stehst auf der Warteliste."),
            (BookingStatus.Waitlisted, false) => ("On the waiting list", "all places are taken. You are on the waiting list."),
            (_, true) => ("Anmeldung bestätigt", "du bist angemeldet."),
            _ => ("Registration confirmed", "you are registered."),
        };
        return Registration(
            page,
            booking,
            subject,
            text,
            german ? "Über den folgenden Link siehst du den aktuellen Stand und kannst dich abmelden." : "Use the following link to see the current state or to cancel.",
            new EmailAction(german ? "Anmeldung ansehen" : "View registration", AppointmentLink(token)));
    }

    /// <summary>
    /// Tells a registered guest about a decision, a place from the waiting list or a cancellation. Without their link:
    /// only its hash is stored, so the mail points to the first one.
    /// </summary>
    public EmailMessage RegistrationChanged(BookingPage page, Booking booking)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var german = IsGerman(booking);
        var confirmed = booking is { CancelledAt: null, Status: BookingStatus.Confirmed };
        var (subject, text) = (booking.CancelledAt is not null, confirmed, german) switch
        {
            (true, _, true) => ("Abgesagt", "deine Anmeldung wurde storniert."),
            (true, _, false) => ("Cancelled", "your registration was cancelled."),
            (_, true, true) => ("Anmeldung bestätigt", "du hast einen Platz."),
            (_, true, false) => ("Registration confirmed", "you have a place."),
            (_, _, true) => ("Anmeldung abgelehnt", "der Veranstalter konnte deine Anmeldung leider nicht annehmen."),
            _ => ("Registration declined", "unfortunately the host could not accept your registration."),
        };
        var hint = !confirmed ? null
            : german ? "Mit dem Link aus unserer ersten E-Mail kannst du dich wieder abmelden."
            : "You can cancel with the link from our first email.";
        return Registration(page, booking, subject, text, hint, new EmailAction(german ? "Zur Veranstaltung" : "View event", PageLink(page.Slug)));
    }

    private EmailMessage Registration(BookingPage page, Booking booking, string subject, string text, string? hint, EmailAction action)
    {
        var german = IsGerman(booking);
        var title = page.TitleIn(booking.Locale);
        var location = page.LocationIn(booking.Locale);
        var message = booking.HostMessage;
        return new EmailTemplate(
            Brand,
            $"{subject}: {title}",
            [.. new[]
            {
                german ? $"Hallo {booking.Name}," : $"Hi {booking.Name},",
                text,
                german ? $"Was: {title}" : $"What: {title}",
                german ? $"Wann: {When(booking)}" : $"When: {When(booking)}",
                location is null ? null : german ? $"Ort: {location}" : $"Where: {location}",
                message is null ? null : german ? $"Nachricht des Veranstalters: {message}" : $"Message from the host: {message}",
                hint,
            }.OfType<string>()],
            action).Render(booking.Email!);
    }

    private static bool IsGerman(Booking booking) => string.Equals(booking.Locale, "de", StringComparison.Ordinal);

    private static string When(Booking booking)
    {
        var zone = DateTimeZoneProviders.Tzdb[booking.TimeZone];
        var (start, end) = (booking.StartUtc.InZone(zone).LocalDateTime, booking.EndUtc.InZone(zone).LocalDateTime);
        return start.Date == end.Date
            ? string.Create(CultureInfo.InvariantCulture, $"{start:uuuu-MM-dd HH:mm}–{end:HH:mm} ({booking.TimeZone})")
            : string.Create(CultureInfo.InvariantCulture, $"{start:uuuu-MM-dd HH:mm} – {end:uuuu-MM-dd HH:mm} ({booking.TimeZone})");
    }
}
