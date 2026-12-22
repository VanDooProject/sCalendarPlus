using System.Text.RegularExpressions;
using NodaTime;

namespace SCalenderPlus.Core.Bookings;

/// <summary>
/// A public appointment page (<c>booking_pages</c>, docs/architecture/booking.md): anyone with the link picks a free
/// slot and fills in <see cref="Form"/>; the appointment becomes an event of <see cref="CalendarId"/>. Slots come
/// from <see cref="Hours"/> minus the busy times of that calendar and of the page's
/// <see cref="BookingBusyCalendar">additional calendars</see>, kept <see cref="BufferBeforeMinutes"/> /
/// <see cref="BufferAfterMinutes"/> apart (<see cref="BookingSlots"/>). Managers of the calendar maintain it.
/// </summary>
public sealed partial class BookingPage
{
    public const int SlugMinLength = 3;
    public const int SlugMaxLength = 60;
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 4000;
    public const int LocationMaxLength = 500;
    public const int TimeZoneMaxLength = 64;
    public const int LanguageMaxLength = 10;
    public const int MinDuration = 5;
    public const int MaxDuration = 24 * 60;
    public const int MaxBuffer = 24 * 60;
    public const int MaxNotice = 90 * 24 * 60;
    public const int MaxHorizonDays = 365;
    public const int MaxBookingsPerDay = 1000;
    public const int MaxBusyCalendars = 20;
    public const int MinGuestDataDays = 1;
    public const int MaxGuestDataDays = 1095;
    public const int ControllerMaxLength = 300;
    public const int PrivacyUrlMaxLength = 500;

    /// <summary>Abuse limit, not a plan limit.</summary>
    public const int MaxPagesPerCalendar = 50;

    public Guid Id { get; set; }

    /// <summary>The calendar that receives the appointments (and always counts as busy).</summary>
    public Guid CalendarId { get; set; }

    /// <summary>The public address <c>/book/{slug}</c>, unique on the instance.</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>
    /// Locale of the page's texts (title, description, location, form); one of <c>UserPreferences.SupportedLocales</c>.
    /// The calendar and the managers' list of bookings always use it.
    /// </summary>
    public string Language { get; set; } = "en";

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>Shown to guests and copied to the event.</summary>
    public string? Location { get; set; }

    /// <summary>Title, description and location for guests who use another language, by locale.</summary>
    public IReadOnlyDictionary<string, BookingPageTexts> Translations { get; set; } = new Dictionary<string, BookingPageTexts>();

    /// <summary>Inactive pages answer 404; existing appointments stay.</summary>
    public bool Active { get; set; } = true;

    /// <summary>When an admin of the instance took the page down after a report: it answers 404 for good, whatever <see cref="Active"/> says.</summary>
    public Instant? TakenDownAt { get; set; }

    /// <summary>IANA zone of <see cref="Hours"/>.</summary>
    public string TimeZone { get; set; } = "UTC";

    public int DurationMinutes { get; set; }

    /// <summary>Distance between offered starts (from the start of each opening range).</summary>
    public int SlotIntervalMinutes { get; set; }

    /// <summary>A slot is offered only when this long before it is free too.</summary>
    public int BufferBeforeMinutes { get; set; }

    /// <summary>A slot is offered only when this long after it is free too.</summary>
    public int BufferAfterMinutes { get; set; }

    /// <summary>Earliest bookable start: now plus this.</summary>
    public int MinNoticeMinutes { get; set; }

    /// <summary>Latest bookable day: today plus this.</summary>
    public int MaxDaysAhead { get; set; }

    /// <summary>Appointments of this page per day; null = unlimited.</summary>
    public int? MaxPerDay { get; set; }

    /// <summary>All-day events (unless marked free) block their days.</summary>
    public bool AllDayEventsBlock { get; set; } = true;

    /// <summary>
    /// Copies the answers into the event's description, where everyone who may read the event sees them.
    /// Off: only managers see them, in the list of bookings.
    /// </summary>
    public bool DetailsInEvent { get; set; }

    /// <summary>Writes the guest's name into the event's title, for everyone who may read the event (feeds and share links too).</summary>
    public bool NameInEvent { get; set; }

    /// <summary>Days after the appointment until the guest's data is deleted (not for current customers).</summary>
    public int GuestDataDays { get; set; } = 90;

    /// <summary>Privacy notice: who is responsible for the guests' data, with contact details.</summary>
    public string? Controller { get; set; }

    /// <summary>Privacy notice: the host's own privacy policy (http or https).</summary>
    public string? PrivacyUrl { get; set; }

    /// <summary>ISO 3166-1 alpha-2: country of phone numbers without prefix and preselected in addresses.</summary>
    public string? DefaultCountry { get; set; }

    /// <summary>
    /// Appointments are stored only in the remote calendar <see cref="RemoteLinkId"/>, not as events of
    /// <see cref="CalendarId"/> (which still blocks times and says who manages the page).
    /// </summary>
    public bool RemoteOnly { get; set; }

    /// <summary>A live-only CalDAV link. Null although <see cref="RemoteOnly"/>: it was disconnected, nothing can be booked.</summary>
    public Guid? RemoteLinkId { get; set; }

    /// <summary>The <see cref="Branding.Brand"/> guests see; of whoever pays for the calendar.</summary>
    public Guid? BrandId { get; set; }

    public BookingHours Hours { get; set; } = BookingHours.Empty;

    public BookingForm Form { get; set; } = BookingForm.Empty;

    /// <summary>Tombstone (no FK).</summary>
    public Guid CreatedBy { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    /// <summary>The title for a guest; the page's own where there is no translation.</summary>
    public string TitleIn(string locale) => Translations.GetValueOrDefault(locale)?.Title ?? Title;

    public string? LocationIn(string locale) => Translations.GetValueOrDefault(locale)?.Location ?? Location;

    /// <summary>Lowercase letters, digits and single inner hyphens.</summary>
    public static bool IsValidSlug(string? slug) =>
        slug is { Length: >= SlugMinLength and <= SlugMaxLength } && SlugPattern().IsMatch(slug);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}

/// <summary>Texts of a page in another language; null = as in the page's language.</summary>
public sealed record BookingPageTexts(string? Title = null, string? Description = null, string? Location = null);

/// <summary>
/// Another calendar whose events block the page's slots (<c>booking_page_busy_calendars</c>). It is read with the
/// permissions of <see cref="AddedBy"/>: once they lose sight of the calendar it no longer counts.
/// </summary>
public sealed class BookingBusyCalendar
{
    public Guid PageId { get; set; }

    public Guid CalendarId { get; set; }

    public Guid AddedBy { get; set; }
}

/// <summary>Who cancelled an appointment (stored as <c>smallint</c>).</summary>
public enum BookingCancelledBy : short
{
    Guest = 0,
    Host = 1,
}

/// <summary>
/// An appointment (<c>bookings</c>): the guest's answers plus the event it created. The event is authoritative for
/// time and existence: moving it moves the appointment, deleting it cancels the appointment. Remote-only appointments
/// (<see cref="IsRemote"/>) have no event here, and neither <see cref="Name"/>, <see cref="Email"/> nor
/// <see cref="Answers"/>: those are only in the event of the remote calendar.
/// </summary>
public sealed class Booking
{
    public const int NameMaxLength = 200;
    public const int EmailMaxLength = 254;
    public const int LocaleMaxLength = 10;
    public const int ClientIpMaxLength = 50;

    public Guid Id { get; set; }

    public Guid PageId { get; set; }

    /// <summary>Null once the event is gone for good.</summary>
    public Guid? EventId { get; set; }

    /// <summary>The remote calendar; null for appointments stored here, and once it was disconnected.</summary>
    public Guid? RemoteLinkId { get; set; }

    /// <summary>Address of the event in the remote calendar.</summary>
    public string? RemoteHref { get; set; }

    /// <summary>When the remote calendar had accepted the event; until then the row only reserves the time.</summary>
    public Instant? RemoteConfirmedAt { get; set; }

    public bool IsRemote => RemoteHref is not null;

    /// <summary>The booked time.</summary>
    public Instant StartUtc { get; set; }

    public Instant EndUtc { get; set; }

    /// <summary>The page's buffers when it was booked; they keep applying to this appointment.</summary>
    public int BufferBeforeMinutes { get; set; }

    public int BufferAfterMinutes { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The first email answer: where mails about the appointment go.</summary>
    public string? Email { get; set; }

    public BookingAnswers Answers { get; set; } = BookingAnswers.Empty;

    /// <summary>The guest is a current customer of the host: nothing is deleted by age.</summary>
    public bool Customer { get; set; }

    /// <summary>When the host ended <see cref="Customer"/>; the days until deletion count from here.</summary>
    public Instant? CustomerEndedAt { get; set; }

    /// <summary>The guest's network address against spam (IPv6: its /64 network); deleted after some days.</summary>
    public string? ClientIp { get; set; }

    /// <summary><c>en</c> or <c>de</c>.</summary>
    public string Locale { get; set; } = "en";

    /// <summary>The zone the guest saw the times in.</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>SHA-256 of the token in the guest's link.</summary>
    public byte[] TokenHash { get; set; } = [];

    public Instant CreatedAt { get; set; }

    public Instant? CancelledAt { get; set; }

    public BookingCancelledBy? CancelledBy { get; set; }

    /// <summary>Optimistic concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}
