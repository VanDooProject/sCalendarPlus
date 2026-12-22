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

    private static bool IsGerman(Booking booking) => string.Equals(booking.Locale, "de", StringComparison.Ordinal);

    private static string When(Booking booking)
    {
        var zone = DateTimeZoneProviders.Tzdb[booking.TimeZone];
        return string.Create(CultureInfo.InvariantCulture, $"{booking.StartUtc.InZone(zone).LocalDateTime:uuuu-MM-dd HH:mm}–{booking.EndUtc.InZone(zone).LocalDateTime:HH:mm} ({booking.TimeZone})");
    }
}
