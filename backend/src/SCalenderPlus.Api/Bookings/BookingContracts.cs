using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using SCalenderPlus.Api.Branding;
using SCalenderPlus.Application.Bookings;
using SCalenderPlus.Application.Branding;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Api.Bookings;

/// <summary>An opening range on every <paramref name="Day"/>, wall clock in the page's zone.</summary>
/// <param name="Day"><c>monday</c> … <c>sunday</c>.</param>
/// <param name="Start"><c>HH:mm</c>.</param>
/// <param name="End"><c>HH:mm</c>, exclusive; <c>24:00</c> = end of the day.</param>
public sealed record WeeklyHoursEntry(string Day, string Start, string End);

/// <summary>An opening range (<c>HH:mm</c>).</summary>
public sealed record HoursRange(string Start, string End);

/// <summary>The hours of one date instead of the weekly ones; no ranges = closed.</summary>
/// <param name="Date"><c>yyyy-MM-dd</c>.</param>
public sealed record DateHoursEntry(string Date, IReadOnlyList<HoursRange> Ranges);

/// <summary>Holds when the select <paramref name="Field"/> was asked and answered with one of <paramref name="Options"/>.</summary>
/// <param name="Field">Key of a select field further up.</param>
/// <param name="Options">Keys of its options.</param>
public sealed record BookingConditionEntry(string Field, IReadOnlyList<string> Options);

/// <summary>A choice of a select.</summary>
/// <param name="Key">Unique in the field: lowercase letters, digits, underscores. Guests answer with it.</param>
/// <param name="Label">In the page's language.</param>
/// <param name="Translations">The label by language.</param>
public sealed record BookingOptionEntry(string Key, string Label, IReadOnlyDictionary<string, string>? Translations = null);

/// <summary>Texts of a field in another language; left out = as in the page's language.</summary>
public sealed record BookingFieldTextsEntry(string? Label = null, string? Help = null, string? PatternMessage = null);

/// <summary>Texts of a page in another language; left out = as in the page's language.</summary>
public sealed record BookingPageTextsEntry(string? Title = null, string? Description = null, string? Location = null);

/// <summary>A form field. The guest's name is always asked and not part of the fields.</summary>
/// <param name="Key">Unique name of the answer: lowercase letters, digits, underscores.</param>
/// <param name="Type"><c>text</c>, <c>textarea</c>, <c>email</c>, <c>phone</c>, <c>address</c>, <c>billing_address</c>, <c>number</c>, <c>date</c>, <c>url</c>, <c>select</c>, <c>checkbox</c>, <c>vat_id</c> or <c>file</c>.</param>
/// <param name="Required">Must be answered (checkbox: must be ticked).</param>
/// <param name="MinLength">text, textarea.</param>
/// <param name="MaxLength">text (≤ 500), textarea (≤ 5000).</param>
/// <param name="Min">number.</param>
/// <param name="Max">number.</param>
/// <param name="Options">select: the choices.</param>
/// <param name="Hidden">Kept, but not asked; guests don't get hidden fields.</param>
/// <param name="ShowIf">Ask the field only after certain answers to an earlier select; default always.</param>
/// <param name="Translations">Label, help and pattern message by language (<c>en</c>, <c>de</c>).</param>
/// <param name="Pattern">text: regular expression the whole answer has to match (≤ 200), without look-around and back references.</param>
/// <param name="PatternMessage">text: what guests read when the answer does not match.</param>
public sealed record BookingFieldEntry(
    string Key,
    string Type,
    string Label,
    bool Required = false,
    string? Help = null,
    int? MinLength = null,
    int? MaxLength = null,
    decimal? Min = null,
    decimal? Max = null,
    IReadOnlyList<BookingOptionEntry>? Options = null,
    bool Hidden = false,
    BookingConditionEntry? ShowIf = null,
    IReadOnlyDictionary<string, BookingFieldTextsEntry>? Translations = null,
    string? Pattern = null,
    string? PatternMessage = null)
{
    public static BookingFieldEntry From(BookingField f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return new(f.Key, BookingFieldTypes.Format(f.Type), f.Label, f.Required, f.Help, f.MinLength, f.MaxLength, f.Min, f.Max,
            f.Options is null ? null : [.. f.Options.Select(o => new BookingOptionEntry(o.Key, o.Label, o.Translations))],
            f.Hidden,
            f.ShowIf is { } c ? new BookingConditionEntry(c.Field, c.Options) : null,
            f.Translations?.ToDictionary(t => t.Key, t => new BookingFieldTextsEntry(t.Value.Label, t.Value.Help, t.Value.PatternMessage)),
            f.Pattern,
            f.PatternMessage);
    }
}

/// <summary>A booking page as its managers see it.</summary>
/// <param name="CalendarId">The calendar that receives the appointments.</param>
/// <param name="Url">The public page.</param>
/// <param name="EmbedUrl">The same page for an iframe on another website.</param>
/// <param name="ScriptUrl">Script that embeds the page with a fitting height.</param>
/// <param name="Language">Language of the texts, <c>en</c> or <c>de</c>.</param>
/// <param name="Translations">Title, description and location by language.</param>
/// <param name="TakenDownAt">An admin of the instance took the page down: guests can't open it any more, whatever active says.</param>
/// <param name="BusyCalendarIds">Additional calendars whose events block slots.</param>
/// <param name="BrandId">The brand guests see while the plan of the calendar's owner includes own branding.</param>
/// <param name="RemoteOnly">Appointments are stored only in the remote calendar.</param>
/// <param name="RemoteCalendarId">Null although remoteOnly: the calendar was disconnected and nothing can be booked.</param>
/// <param name="Kind"><c>appointment</c> (guests pick a free time) or <c>event</c> (they register for events, see <c>…/dates</c>).</param>
/// <param name="RequiresApproval">event: the host approves every guest.</param>
/// <param name="MaxAttendees">event: guests per date unless the event has its own maximum; null = unlimited.</param>
/// <param name="Waitlist">event: full dates take guests on a waiting list.</param>
/// <param name="Files">What fields of type <c>file</c> take; null: the instance has no file storage, none can be added and guests are not asked existing ones.</param>
public sealed record BookingPageResponse(
    Guid Id,
    Guid CalendarId,
    string Kind,
    bool RequiresApproval,
    int? MaxAttendees,
    bool Waitlist,
    string Slug,
    string Url,
    string EmbedUrl,
    string ScriptUrl,
    string Language,
    string Title,
    string? Description,
    string? Location,
    IReadOnlyDictionary<string, BookingPageTextsEntry> Translations,
    bool Active,
    DateTimeOffset? TakenDownAt,
    string TimeZone,
    int DurationMinutes,
    int SlotIntervalMinutes,
    int BufferBeforeMinutes,
    int BufferAfterMinutes,
    int MinNoticeMinutes,
    int MaxDaysAhead,
    int? MaxPerDay,
    bool AllDayEventsBlock,
    bool DetailsInEvent,
    bool NameInEvent,
    int GuestDataDays,
    string? Controller,
    string? PrivacyUrl,
    string? DefaultCountry,
    Guid? BrandId,
    IReadOnlyList<Guid> BusyCalendarIds,
    bool RemoteOnly,
    Guid? RemoteCalendarId,
    BookingFileLimitsResponse? Files,
    IReadOnlyList<WeeklyHoursEntry> WeeklyHours,
    IReadOnlyList<DateHoursEntry> DateHours,
    IReadOnlyList<BookingFieldEntry> Fields,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static BookingPageResponse From(BookingPageView view, BookingEmails links)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(links);
        var p = view.Page;
        return new(
            p.Id,
            p.CalendarId,
            BookingInput.Kind(p.Kind),
            p.RequiresApproval,
            p.MaxAttendees,
            p.Waitlist,
            p.Slug,
            links.PageLink(p.Slug).AbsoluteUri,
            links.EmbedLink(p.Slug).AbsoluteUri,
            links.EmbedScript.AbsoluteUri,
            p.Language,
            p.Title,
            p.Description,
            p.Location,
            BookingInput.Texts(p),
            p.Active,
            p.TakenDownAt?.ToDateTimeOffset(),
            p.TimeZone,
            p.DurationMinutes,
            p.SlotIntervalMinutes,
            p.BufferBeforeMinutes,
            p.BufferAfterMinutes,
            p.MinNoticeMinutes,
            p.MaxDaysAhead,
            p.MaxPerDay,
            p.AllDayEventsBlock,
            p.DetailsInEvent,
            p.NameInEvent,
            p.GuestDataDays,
            p.Controller,
            p.PrivacyUrl,
            p.DefaultCountry,
            p.BrandId,
            view.BusyCalendarIds,
            p.RemoteOnly,
            p.RemoteLinkId,
            view.Files is { } files ? BookingFileLimitsResponse.From(files) : null,
            [.. p.Hours.Weekly.OrderBy(d => d.Key).SelectMany(d => d.Value.Select(r => new WeeklyHoursEntry(BookingInput.DayName(d.Key), MinuteRange.Format(r.Start), MinuteRange.Format(r.End))))],
            [.. p.Hours.Dates.Select(d => new DateHoursEntry(LocalDatePattern.Iso.Format(d.Date), [.. d.Ranges.Select(r => new HoursRange(MinuteRange.Format(r.Start), MinuteRange.Format(r.End)))]))],
            [.. p.Form.Fields.Select(BookingFieldEntry.From)],
            p.CreatedAt.ToDateTimeOffset(),
            p.UpdatedAt.ToDateTimeOffset());
    }
}

public sealed record BookingPageListResponse(IReadOnlyList<BookingPageResponse> Items);

/// <summary>A connected remote calendar that can hold a page's appointments.</summary>
/// <param name="Account">Name of the connected account.</param>
/// <param name="NeedsReconnect">The server refused the sign-in; nothing can be booked until the account is reconnected.</param>
public sealed record BookingRemoteCalendarResponse(Guid Id, string Name, string Account, bool NeedsReconnect);

public sealed record BookingRemoteCalendarListResponse(IReadOnlyList<BookingRemoteCalendarResponse> Items);

/// <summary>All settings of a booking page; members left out get their default.</summary>
public class SaveBookingPageRequest
{
    [Required]
    public string Title { get; init; } = string.Empty;

    /// <summary>The end of the public address: 3–60 lowercase letters, digits and hyphens. Default: made from the title (create), unchanged (update).</summary>
    public string? Slug { get; init; }

    public string? Description { get; init; }

    /// <summary>Shown to guests and copied to the event.</summary>
    public string? Location { get; init; }

    /// <summary>Language of all texts of the page and its form: <c>en</c> (default) or <c>de</c>.</summary>
    public string? Language { get; init; }

    /// <summary>Title, description and location by other language, for guests who use it.</summary>
    public IReadOnlyDictionary<string, BookingPageTextsEntry>? Translations { get; init; }

    /// <summary>Default true; inactive pages answer 404.</summary>
    public bool? Active { get; init; }

    /// <summary>IANA zone of the opening hours.</summary>
    [Required]
    public string TimeZone { get; init; } = string.Empty;

    /// <summary>5–1440; required for appointments, ignored on event pages like hours, buffers and busy calendars.</summary>
    public int? DurationMinutes { get; init; }

    /// <summary>Distance between offered starts, 5–1440; default: the duration.</summary>
    public int? SlotIntervalMinutes { get; init; }

    /// <summary>Offer a time only when this many minutes before it are free too (0–1440, default 0).</summary>
    public int? BufferBeforeMinutes { get; init; }

    /// <summary>Offer a time only when this many minutes after it are free too (0–1440, default 0).</summary>
    public int? BufferAfterMinutes { get; init; }

    /// <summary>Shortest time between booking and start (up to 90 days, default 0).</summary>
    public int? MinNoticeMinutes { get; init; }

    /// <summary>How many days ahead can be booked (1–365, default 60).</summary>
    public int? MaxDaysAhead { get; init; }

    /// <summary>Appointments of this page per day; default unlimited.</summary>
    public int? MaxPerDay { get; init; }

    /// <summary>All-day events (unless marked free) block their days; default true.</summary>
    public bool? AllDayEventsBlock { get; init; }

    /// <summary>Copy the answers into the event's description, visible to everyone who may read the event; default false.</summary>
    public bool? DetailsInEvent { get; init; }

    /// <summary>Write the guest's name into the event's title, visible to everyone who may read the event, also in feeds and share links; default false.</summary>
    public bool? NameInEvent { get; init; }

    /// <summary>Days after the appointment until the guest's data is deleted (1–1095); default: the instance's, usually 90. Not for current customers.</summary>
    public int? GuestDataDays { get; init; }

    /// <summary>Privacy notice: who is responsible for the guests' data, with contact details (up to 300 characters).</summary>
    public string? Controller { get; init; }

    /// <summary>Privacy notice: link to the host's privacy policy.</summary>
    public string? PrivacyUrl { get; init; }

    /// <summary>ISO 3166-1 alpha-2; for phone numbers without country code and preselected in addresses.</summary>
    public string? DefaultCountry { get; init; }

    /// <summary>One of GET /calendars/{id}/brands; default: the product's look.</summary>
    public Guid? BrandId { get; init; }

    /// <summary>Additional calendars whose events block times, as seen by whoever adds them.</summary>
    public IReadOnlyList<Guid>? BusyCalendarIds { get; init; }

    /// <summary>
    /// Store appointments only in the remote calendar <c>remoteCalendarId</c>: name and answers go into the event
    /// there and are not kept here. Default false.
    /// </summary>
    public bool? RemoteOnly { get; init; }

    /// <summary>One of <c>GET /booking-pages/remote-calendars</c>; required to turn <c>remoteOnly</c> on.</summary>
    public Guid? RemoteCalendarId { get; init; }

    /// <summary>Event pages: the host approves every guest; default false.</summary>
    public bool? RequiresApproval { get; init; }

    /// <summary>Event pages: confirmed guests per date (1–10000) unless the event has its own maximum; default unlimited.</summary>
    public int? MaxAttendees { get; init; }

    /// <summary>Event pages: full dates take guests on a waiting list; without approval they move up on their own. Default false.</summary>
    public bool? Waitlist { get; init; }

    public IReadOnlyList<WeeklyHoursEntry>? WeeklyHours { get; init; }

    public IReadOnlyList<DateHoursEntry>? DateHours { get; init; }

    public IReadOnlyList<BookingFieldEntry>? Fields { get; init; }

    public BookingPageSettings Parse() => new(
        Title,
        TimeZone,
        DurationMinutes ?? 0,
        BookingInput.Hours(WeeklyHours ?? [], DateHours ?? []),
        BookingInput.Form(Fields ?? []),
        Slug,
        Description,
        Location,
        Active ?? true,
        SlotIntervalMinutes,
        BufferBeforeMinutes ?? 0,
        BufferAfterMinutes ?? 0,
        MinNoticeMinutes ?? 0,
        MaxDaysAhead ?? 60,
        MaxPerDay,
        AllDayEventsBlock ?? true,
        DetailsInEvent ?? false,
        DefaultCountry,
        BusyCalendarIds,
        Language ?? "en",
        Translations?.ToDictionary(t => t.Key, t => new BookingPageTexts(t.Value?.Title, t.Value?.Description, t.Value?.Location)),
        NameInEvent ?? false,
        GuestDataDays,
        Controller,
        PrivacyUrl,
        RemoteOnly ?? false,
        RemoteCalendarId,
        BrandId,
        RequiresApproval: RequiresApproval ?? false,
        MaxAttendees: MaxAttendees,
        Waitlist: Waitlist ?? false);
}

public sealed class CreateBookingPageRequest : SaveBookingPageRequest
{
    /// <summary>The calendar that receives the appointments; needs <c>manage</c>.</summary>
    [Required]
    public Guid CalendarId { get; init; }

    /// <summary><c>appointment</c> (default) or <c>event</c>; cannot be changed later.</summary>
    public string? Kind { get; init; }

    public BookingPageSettings ParseCreate() => Parse() with { Kind = BookingInput.ParseKind(Kind) };
}

/// <summary>What the privacy notice tells guests.</summary>
/// <param name="Controller">Who is responsible, with contact details; null when the host did not say.</param>
/// <param name="GuestDataDays">Days after the appointment until the data is deleted.</param>
/// <param name="IpDays">Days the network address is kept; 0 = not stored.</param>
/// <param name="NameInEvent">The name is visible to everyone who may read the host's calendar.</param>
/// <param name="DetailsInEvent">The answers are visible to everyone who may read the host's calendar.</param>
/// <param name="RemoteOnly">Name and answers are only in the host's calendar on another server, where the host deletes them; <paramref name="GuestDataDays"/> counts for the rest.</param>
public sealed record BookingPrivacyResponse(string? Controller, string? PolicyUrl, int GuestDataDays, int IpDays, bool NameInEvent, bool DetailsInEvent, bool RemoteOnly);

/// <summary>What fields of type <c>file</c> take.</summary>
/// <param name="MaxCount">Files per field.</param>
/// <param name="MaxBytes">Size of one file.</param>
/// <param name="Types">Content types.</param>
/// <param name="Days">Days after the appointment until the files are deleted.</param>
public sealed record BookingFileLimitsResponse(int MaxCount, int MaxBytes, IReadOnlyList<string> Types, int Days)
{
    public static BookingFileLimitsResponse From(BookingFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new(options.MaxCount, options.MaxBytes, BookingFileTypes.All, options.Days);
    }
}

/// <param name="Token">The answer to the field: <c>[token, …]</c>. Usable once, for two hours.</param>
/// <param name="Name">The file name as stored.</param>
public sealed record UploadedBookingFileResponse(string Token, string Name, int Size);

/// <summary>A booking page as guests see it.</summary>
/// <param name="Kind"><c>appointment</c>: pick one of <c>…/slots</c>; <c>event</c>: pick one of <c>…/dates</c>.</param>
/// <param name="RequiresApproval">The host decides about every registration.</param>
/// <param name="Language">Language of the texts; <paramref name="Translations"/> and the fields' have the others.</param>
/// <param name="FirstDate">First day that can have free times (in <paramref name="TimeZone"/>).</param>
/// <param name="LastDate">Last day that can be booked.</param>
/// <param name="Files">Null when the form has no fields for files.</param>
/// <param name="Brand">Show this instead of the product's name and logo; null: the product's.</param>
/// <param name="PoweredBy">Name the product on the page.</param>
public sealed record PublicBookingPageResponse(
    string Slug,
    string Kind,
    bool RequiresApproval,
    string Language,
    string Title,
    string? Description,
    string? Location,
    IReadOnlyDictionary<string, BookingPageTextsEntry> Translations,
    string TimeZone,
    int DurationMinutes,
    string FirstDate,
    string LastDate,
    string? DefaultCountry,
    BookingPrivacyResponse Privacy,
    BookingFileLimitsResponse? Files,
    IReadOnlyList<BookingFieldEntry> Fields,
    PublicBrandResponse? Brand,
    bool PoweredBy)
{
    public static PublicBookingPageResponse From(BookingPage page, BookingFiles files, PageLook look, int ipDays, Instant now)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(look);
        var fields = files.Usable(page.Form).Visible().Fields;
        var zone = DateTimeZoneProviders.Tzdb[page.TimeZone];
        return new(
            page.Slug,
            BookingInput.Kind(page.Kind),
            page.RequiresApproval,
            page.Language,
            page.Title,
            page.Description,
            page.Location,
            BookingInput.Texts(page),
            page.TimeZone,
            page.DurationMinutes,
            LocalDatePattern.Iso.Format((now + Duration.FromMinutes(page.MinNoticeMinutes)).InZone(zone).Date),
            LocalDatePattern.Iso.Format(now.InZone(zone).Date.PlusDays(page.MaxDaysAhead)),
            page.DefaultCountry,
            new BookingPrivacyResponse(page.Controller, page.PrivacyUrl, page.GuestDataDays, ipDays, page.RemoteOnly || page.NameInEvent, page.RemoteOnly || page.DetailsInEvent, page.RemoteOnly),
            fields.Any(f => f.Type == BookingFieldType.File) ? BookingFileLimitsResponse.From(files.Limits) : null,
            [.. fields.Select(BookingFieldEntry.From)],
            PublicBrandResponse.From(look.Brand),
            look.PoweredBy);
    }
}

/// <summary>A time that can be booked.</summary>
public sealed record BookingSlotResponse(DateTimeOffset Start, DateTimeOffset End);

public sealed record BookingSlotsResponse(string TimeZone, IReadOnlyList<BookingSlotResponse> Items);

public sealed class CreateBookingRequest
{
    /// <summary>Appointment pages: the <c>start</c> of a free slot.</summary>
    public DateTimeOffset? Start { get; init; }

    /// <summary>Event pages: the <c>key</c> of a date.</summary>
    [StringLength(100)]
    public string? Date { get; init; }

    [Required]
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Answers by field key: a string (number: also a JSON number; date: <c>yyyy-MM-dd</c>), checkbox <c>true</c>/<c>false</c>,
    /// addresses <c>{ street, line2?, postalCode, city, region?, country }</c>, billing addresses also
    /// <c>{ name, company?, vatId? }</c>, files a list of the tokens of <c>POST …/files</c>.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement>? Answers { get; init; }

    /// <summary>Language of mails: <c>en</c> (default) or <c>de</c>.</summary>
    public string? Locale { get; init; }

    /// <summary>The guest's IANA zone, for times in mails; default: the page's.</summary>
    public string? TimeZone { get; init; }
}

public sealed class SetBookingCustomerRequest
{
    [Required]
    public bool Customer { get; init; }
}

public sealed class BookingTokenRequest
{
    /// <summary>The <c>token</c> of the appointment link.</summary>
    [Required]
    [StringLength(200)]
    public string Token { get; init; } = string.Empty;
}

/// <summary>An appointment as its guest sees it, in the language it was booked in.</summary>
/// <param name="Kind"><c>appointment</c> or <c>event</c> (a registration).</param>
/// <param name="Status"><c>confirmed</c> or <c>cancelled</c>; registrations also <c>pending</c>, <c>waitlisted</c> and <c>declined</c>.</param>
/// <param name="Message">What the host wrote with the last decision.</param>
/// <param name="Name">Empty when the appointment is stored only in the host's own calendar.</param>
/// <param name="CanCancel">Not cancelled, not started yet, and the host's calendar is still connected.</param>
/// <param name="MayHaveChanged">The host's own calendar did not answer: time and status are as booked.</param>
/// <param name="Brand">As in the booking page.</param>
/// <param name="PoweredBy">As in the booking page.</param>
public sealed record GuestBookingResponse(
    string PageSlug,
    string Title,
    string? Location,
    string Name,
    DateTimeOffset Start,
    DateTimeOffset End,
    string TimeZone,
    string Kind,
    string Status,
    string? Message,
    bool CanCancel,
    bool MayHaveChanged,
    PublicBrandResponse? Brand,
    bool PoweredBy)
{
    public static GuestBookingResponse From(BookingView view, PageLook look, Instant now)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(look);
        return new(
            view.Page.Slug,
            view.Page.TitleIn(view.Booking.Locale),
            view.Page.LocationIn(view.Booking.Locale),
            view.Booking.Name,
            view.Start.ToDateTimeOffset(),
            view.End.ToDateTimeOffset(),
            view.Booking.TimeZone,
            BookingInput.Kind(view.Page.Kind),
            BookingInput.Status(view),
            view.Booking.HostMessage,
            !view.Cancelled && view.Booking.Status != BookingStatus.Declined && view.Start > now && view.Remote != RemoteState.Disconnected,
            !view.Cancelled && (view.Remote is RemoteState.AsBooked or RemoteState.Disconnected),
            PublicBrandResponse.From(look.Brand),
            look.PoweredBy);
    }
}

/// <param name="Token">Opens the appointment later (<c>POST /public/bookings/lookup</c>, <c>/cancel</c>); shown once.</param>
/// <param name="Url">The appointment page with the token.</param>
/// <param name="EmailSent">A confirmation is on its way to the answered email address.</param>
public sealed record CreatedBookingResponse(GuestBookingResponse Booking, string Token, string Url, bool EmailSent);

/// <summary>An answered address; <c>name</c>, <c>company</c>, <c>vatId</c> only for billing addresses.</summary>
public sealed record BookingAddressResponse(string Street, string? Line2, string PostalCode, string City, string? Region, string Country, string? Name, string? Company, string? VatId);

/// <summary>An answer with label and type of the field at booking time.</summary>
/// <param name="Text">Phone in E.164, date <c>yyyy-MM-dd</c>, checkbox <c>true</c>/<c>false</c>, addresses as lines.</param>
public sealed record BookingAnswerResponse(string Key, string Type, string Label, string Text, BookingAddressResponse? Address, IReadOnlyList<BookingAnswerFileResponse>? Files);

/// <param name="Available">Can be downloaded; false once it was deleted by age.</param>
public sealed record BookingAnswerFileResponse(Guid Id, string Name, int Size, bool Available);

/// <summary>An appointment as managers of the calendar see it.</summary>
/// <param name="EventId">The event in the calendar; null once it is gone for good.</param>
/// <param name="Status"><c>confirmed</c> or <c>cancelled</c>; registrations also <c>pending</c>, <c>waitlisted</c> and <c>declined</c>.</param>
/// <param name="Message">What the host wrote to the guest with the last decision.</param>
/// <param name="CancelledBy"><c>guest</c> or <c>host</c>; null also when the event was deleted in the calendar.</param>
/// <param name="Customer">Marked as a current customer: not deleted by age.</param>
/// <param name="DeleteAfter">When the guest's data is deleted; null for current customers. An event in a remote calendar stays.</param>
/// <param name="RemoteOnly">Stored only in the remote calendar: name, email and answers are empty here, and time and status are as booked.</param>
public sealed record BookingResponse(
    Guid Id,
    Guid? EventId,
    DateTimeOffset Start,
    DateTimeOffset End,
    string Name,
    string? Email,
    IReadOnlyList<BookingAnswerResponse> Answers,
    string Status,
    string? Message,
    string? CancelledBy,
    bool Customer,
    DateTimeOffset? DeleteAfter,
    bool RemoteOnly,
    DateTimeOffset CreatedAt)
{
    public static BookingResponse From(BookingView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var b = view.Booking;
        return new(
            b.Id,
            b.EventId,
            view.Start.ToDateTimeOffset(),
            view.End.ToDateTimeOffset(),
            b.Name,
            b.Email,
            [.. b.Answers.Items.Select(a => new BookingAnswerResponse(
                a.Key,
                BookingFieldTypes.Format(a.Type),
                a.Label,
                a.Text,
                a.Address is { } x ? new BookingAddressResponse(x.Street, x.Line2, x.PostalCode, x.City, x.Region, x.Country, x.Name, x.Company, x.VatId) : null,
                a.Files is null ? null : [.. a.Files.Select(f => new BookingAnswerFileResponse(f.Id, f.Name, f.Size, view.Files?.Contains(f.Id) ?? false))]))],
            BookingInput.Status(view),
            b.HostMessage,
            b.CancelledBy?.ToString().ToLowerInvariant(),
            b.Customer,
            b.Customer ? null : (Instant.Max(view.End, b.CustomerEndedAt ?? view.End) + Duration.FromDays(view.Page.GuestDataDays)).ToDateTimeOffset(),
            b.IsRemote,
            b.CreatedAt.ToDateTimeOffset());
    }
}

/// <param name="NextCursor">Pass as <c>cursor</c> for the next page; null on the last page.</param>
public sealed record BookingListResponse(IReadOnlyList<BookingResponse> Items, string? NextCursor);

/// <summary>A date guests can register for.</summary>
/// <param name="Key">Goes into <c>date</c> of the registration, and as <c>?date=</c> into a link to the page that opens with it.</param>
/// <param name="SeatsLeft">Null = unlimited.</param>
/// <param name="State"><c>open</c>, <c>waitlist</c> (full, but the waiting list is open), <c>full</c> or <c>closed</c>.</param>
public sealed record PublicBookingDateResponse(string Key, DateTimeOffset Start, DateTimeOffset End, int? SeatsLeft, string State);

/// <param name="Truncated">There are more dates than listed (200).</param>
public sealed record PublicBookingDatesResponse(IReadOnlyList<PublicBookingDateResponse> Items, bool Truncated)
{
    public static PublicBookingDatesResponse From(PageDates dates)
    {
        ArgumentNullException.ThrowIfNull(dates);
        return new(
            [.. dates.Dates.Select(d => new PublicBookingDateResponse(d.Key, d.Start.ToDateTimeOffset(), d.End.ToDateTimeOffset(), SeatsLeft(d), BookingInput.Snake(d.State)))],
            dates.Truncated);
    }

    internal static int? SeatsLeft(RegistrationDate date) => date.MaxAttendees is { } max ? Math.Max(0, max - date.Counts.Confirmed) : null;
}

/// <summary>An event guests can register for.</summary>
/// <param name="Recurring">Every occurrence is a date of its own.</param>
/// <param name="MaxAttendees">Its own maximum; null = the page's.</param>
/// <param name="Problem">Why it has no dates: <c>other_calendar</c> or <c>all_day</c>; null = none.</param>
public sealed record BookingEventResponse(Guid EventId, string Title, bool Recurring, int? MaxAttendees, string? Problem);

/// <summary>A date with its numbers of guests.</summary>
/// <param name="RecurrenceId">The occurrence of a series.</param>
/// <param name="MaxAttendees">Null = unlimited.</param>
/// <param name="Url">The public page with this date.</param>
public sealed record BookingDateResponse(
    string Key,
    Guid EventId,
    string? RecurrenceId,
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    int? MaxAttendees,
    int Confirmed,
    int Pending,
    int Waitlisted,
    string State,
    bool Cancelled,
    string Url)
{
    public static BookingDateResponse From(RegistrationDate d, BookingPage page, BookingEmails links)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(links);
        return new(
            d.Key,
            d.Event.Id,
            d.Key.Split(':', 2) is [_, var id] ? id : null,
            d.Title,
            d.Start.ToDateTimeOffset(),
            d.End.ToDateTimeOffset(),
            d.MaxAttendees,
            d.Counts.Confirmed,
            d.Counts.Pending,
            d.Counts.Waitlisted,
            BookingInput.Snake(d.State),
            d.Cancelled,
            $"{links.PageLink(page.Slug).AbsoluteUri}?date={Uri.EscapeDataString(d.Key)}");
    }
}

/// <param name="Items">Coming dates, and past ones with registrations, by start.</param>
/// <param name="Truncated">There are more dates than listed (200).</param>
public sealed record BookingDatesResponse(IReadOnlyList<BookingEventResponse> Events, IReadOnlyList<BookingDateResponse> Items, bool Truncated)
{
    public static BookingDatesResponse From(PageDates dates, BookingEmails links)
    {
        ArgumentNullException.ThrowIfNull(dates);
        return new(
            [.. dates.Events.Select(e => new BookingEventResponse(e.Event.Id, e.Event.Title, e.Event.IsSeries, e.Link.MaxAttendees, e.Problem is { } problem ? BookingInput.Snake(problem) : null))],
            [.. dates.Dates.Select(d => BookingDateResponse.From(d, dates.Page, links))],
            dates.Truncated);
    }
}

public sealed class LinkBookingEventRequest
{
    /// <summary>Guests per date of this event (1–10000); null = the page's maximum.</summary>
    public int? MaxAttendees { get; init; }
}

public sealed class DecideBookingRequest
{
    /// <summary>Shown to the guest and part of the mail (up to 1000 characters).</summary>
    public string? Message { get; init; }
}

public sealed class CancelBookingDateRequest
{
    /// <summary>The <c>key</c> of the date.</summary>
    [Required]
    [StringLength(100)]
    public string Date { get; init; } = string.Empty;

    /// <summary>Shown to the guests and part of the mail (up to 1000 characters).</summary>
    public string? Message { get; init; }
}

/// <summary>Who registered for an event through a booking page.</summary>
/// <param name="PageId">Null: nobody can register for the event (then the rest is empty).</param>
/// <param name="CanManage">I manage the page and may open it.</param>
/// <param name="Names">Confirmed guests by name; null when the page shows them only to managers.</param>
public sealed record EventRegistrationsResponse(Guid? PageId, bool CanManage, BookingDateResponse? Date, IReadOnlyList<string>? Names);

/// <summary>Parses the text formats of booking requests (<c>400 validation_failed</c> with the field).</summary>
internal static class BookingInput
{
    public static Dictionary<string, BookingPageTextsEntry> Texts(BookingPage page) =>
        page.Translations.ToDictionary(t => t.Key, t => new BookingPageTextsEntry(t.Value.Title, t.Value.Description, t.Value.Location));

    public static string DayName(IsoDayOfWeek day) => day.ToString().ToLowerInvariant();

    public static string Status(BookingView view) => view.Cancelled ? "cancelled" : Snake(view.Booking.Status);

    /// <summary><c>OtherCalendar</c> → <c>other_calendar</c>.</summary>
    public static string Snake<T>(T value)
        where T : struct, Enum => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    public static string Kind(BookingPageKind kind) => Snake(kind);

    public static BookingPageKind ParseKind(string? kind) => kind switch
    {
        null or "appointment" => BookingPageKind.Appointment,
        "event" => BookingPageKind.Event,
        _ => throw Validation.Failed("kind", "Use appointment or event."),
    };

    public static LocalDate Date(string? value, string field) =>
        value is not null && LocalDatePattern.Iso.Parse(value) is { Success: true, Value: { Year: >= 1970 and <= 9000 } date }
            ? date
            : throw Validation.Failed(field, "Use a date like 2026-11-02.");

    public static BookingHours Hours(IReadOnlyList<WeeklyHoursEntry> weekly, IReadOnlyList<DateHoursEntry> dates) => new(
        weekly.Select((entry, i) => entry is not null && _days.TryGetValue(entry.Day ?? string.Empty, out var day)
                ? (Day: day, Range: Range(entry.Start, entry.End, $"weeklyHours[{i}]"))
                : throw Validation.Failed($"weeklyHours[{i}].day", "Use monday to sunday."))
            .GroupBy(e => e.Day, e => e.Range)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MinuteRange>)[.. g]),
        [.. dates.Select((entry, i) => new DateHours(
            Date(entry?.Date, $"dateHours[{i}].date"),
            [.. (entry!.Ranges ?? []).Select(r => Range(r?.Start, r?.End, $"dateHours[{i}].ranges"))]))]);

    public static BookingForm Form(IReadOnlyList<BookingFieldEntry> fields) => new([.. fields.Select((f, i) =>
        BookingFieldTypes.TryParse(f?.Type, out var type)
            ? new BookingField(f!.Key, type, f.Label, f.Required, f.Help, f.MinLength, f.MaxLength, f.Min, f.Max,
                f.Options is null ? null : [.. f.Options.Select(o => new BookingOption(o?.Key ?? string.Empty, o?.Label ?? string.Empty, o?.Translations))],
                f.Hidden,
                f.ShowIf is { } c ? new BookingCondition(c.Field, c.Options) : null,
                f.Translations?.ToDictionary(t => t.Key, t => new BookingFieldTexts(t.Value?.Label, t.Value?.Help, t.Value?.PatternMessage)),
                f.Pattern,
                f.PatternMessage)
            : throw Validation.Failed($"fields[{i}].type", $"Use one of: {string.Join(", ", BookingFieldTypes.Names)}."))]);

    private static readonly Dictionary<string, IsoDayOfWeek> _days =
        Enum.GetValues<IsoDayOfWeek>().Where(d => d != IsoDayOfWeek.None).ToDictionary(DayName, StringComparer.Ordinal);

    private static MinuteRange Range(string? start, string? end, string field) =>
        MinuteRange.TryParse(start, out var from) && MinuteRange.TryParse(end, out var to)
            ? new MinuteRange(from, to)
            : throw Validation.Failed(field, "Use times like 09:00 (24:00 for the end of the day).");
}
