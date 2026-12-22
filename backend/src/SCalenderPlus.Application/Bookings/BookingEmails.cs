using System.Globalization;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Configuration;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Branding;

namespace SCalenderPlus.Application.Bookings;

/// <summary>
/// Mails to guests (en, de) and the links of booking pages. With email turned off nothing is sent; the guest gets
/// the appointment link on the confirmation screen either way. A page with a customer's <see cref="Brand"/> sends them in
/// its name and color; the sender address stays the instance's, answers go to the customer.
/// </summary>
public sealed class BookingEmails(IOptions<AppOptions> options, IOptions<BrandOptions> product)
{
    /// <summary>Web app route of the guest's appointment; the token in the query is masked in access logs.</summary>
    public const string AppointmentPath = "appointment";
    public const string PagePath = "book";

    public Uri PageLink(string slug) => new(BaseUrl, $"{PagePath}/{slug}");

    public Uri EmbedLink(string slug) => new(BaseUrl, $"embed/{PagePath}/{slug}");

    public Uri EmbedScript => new(BaseUrl, "embed.js");

    public Uri AppointmentLink(string token) => new(BaseUrl, $"{AppointmentPath}?token={Uri.EscapeDataString(token)}");

    private Uri BaseUrl => new(options.Value.PublicBaseUrl.TrimEnd('/') + "/");

    public EmailMessage Confirmation(BookingPage page, Booking booking, string token, Brand? brand = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var german = IsGerman(booking);
        var sender = Sender(brand);
        var title = page.TitleIn(booking.Locale);
        var location = page.LocationIn(booking.Locale);
        var where = location is null ? null : german ? $"Ort: {location}" : $"Where: {location}";
        var template = german
            ? new EmailTemplate(
                sender,
                $"Termin bestätigt: {title}",
                [.. new[] { $"Hallo {booking.Name},", "dein Termin ist gebucht.", $"Wann: {When(booking)}", where, "Über den folgenden Link kannst du den Termin ansehen oder absagen." }.OfType<string>()],
                new EmailAction("Termin ansehen", AppointmentLink(token)))
            : new EmailTemplate(
                sender,
                $"Appointment confirmed: {title}",
                [.. new[] { $"Hi {booking.Name},", "your appointment is booked.", $"When: {When(booking)}", where, "Use the following link to view or cancel it." }.OfType<string>()],
                new EmailAction("View appointment", AppointmentLink(token)));
        return Render(template, booking, brand);
    }

    public EmailMessage Cancellation(BookingPage page, Booking booking, Brand? brand = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(booking);
        var sender = Sender(brand);
        var title = page.TitleIn(booking.Locale);
        var template = IsGerman(booking)
            ? new EmailTemplate(sender, $"Termin abgesagt: {title}", [$"Hallo {booking.Name},", $"dein Termin am {When(booking)} wurde abgesagt."], new EmailAction("Neuen Termin buchen", PageLink(page.Slug)))
            : new EmailTemplate(sender, $"Appointment cancelled: {title}", [$"Hi {booking.Name},", $"your appointment on {When(booking)} was cancelled."], new EmailAction("Book another time", PageLink(page.Slug)));
        return Render(template, booking, brand);
    }

    /// <summary>Name and contact address in the mail: the customer's when the page has a brand.</summary>
    private BrandOptions Sender(Brand? brand) =>
        brand is null ? product.Value : new BrandOptions { ProductName = brand.Name, SupportEmail = brand.ReplyTo, DiscreetMessages = product.Value.DiscreetMessages };

    private static EmailMessage Render(EmailTemplate template, Booking booking, Brand? brand)
    {
        if (brand?.Color is { } color)
        {
            template = template with { ActionColors = (color, Brand.TextOn(color)) };
        }

        return template.Render(booking.Email!) with { FromName = brand?.Name, ReplyTo = brand?.ReplyTo };
    }

    private static bool IsGerman(Booking booking) => string.Equals(booking.Locale, "de", StringComparison.Ordinal);

    private static string When(Booking booking)
    {
        var zone = DateTimeZoneProviders.Tzdb[booking.TimeZone];
        return string.Create(CultureInfo.InvariantCulture, $"{booking.StartUtc.InZone(zone).LocalDateTime:uuuu-MM-dd HH:mm}–{booking.EndUtc.InZone(zone).LocalDateTime:HH:mm} ({booking.TimeZone})");
    }
}
