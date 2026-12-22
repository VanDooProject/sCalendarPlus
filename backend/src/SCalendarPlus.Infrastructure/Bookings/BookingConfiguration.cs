using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NodaTime;
using NodaTime.Text;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Infrastructure.Bookings;

/// <summary><c>booking_pages</c>, <c>booking_page_busy_calendars</c>, <c>booking_page_events</c>, <c>bookings</c> and <c>booking_files</c> (docs/architecture/data-model.md).</summary>
internal sealed class BookingConfiguration :
    IEntityTypeConfiguration<BookingPage>,
    IEntityTypeConfiguration<BookingBusyCalendar>,
    IEntityTypeConfiguration<BookingPageEvent>,
    IEntityTypeConfiguration<Booking>,
    IEntityTypeConfiguration<BookingFile>
{
    public void Configure(EntityTypeBuilder<BookingPage> builder)
    {
        builder.ToTable("booking_pages", t => t.HasCheckConstraint("ck_booking_pages_remote", "remote_only OR remote_link_id IS NULL"));
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Kind).HasConversion<short>();
        builder.Property(p => p.Slug).HasMaxLength(BookingPage.SlugMaxLength);
        builder.Property(p => p.Title).HasMaxLength(BookingPage.TitleMaxLength);
        builder.Property(p => p.Description).HasMaxLength(BookingPage.DescriptionMaxLength);
        builder.Property(p => p.Location).HasMaxLength(BookingPage.LocationMaxLength);
        builder.Property(p => p.TimeZone).HasMaxLength(BookingPage.TimeZoneMaxLength);
        builder.Property(p => p.Language).HasMaxLength(BookingPage.LanguageMaxLength);
        builder.Property(p => p.Translations).HasColumnType("jsonb").HasConversion(t => BookingJson.Write(t), json => BookingJson.Read<IReadOnlyDictionary<string, BookingPageTexts>>(json));
        builder.Property(p => p.DefaultCountry).HasMaxLength(2);
        builder.Property(p => p.GuestDataDays).HasDefaultValue(90).HasSentinel(0);
        builder.Property(p => p.Controller).HasMaxLength(BookingPage.ControllerMaxLength);
        builder.Property(p => p.PrivacyUrl).HasMaxLength(BookingPage.PrivacyUrlMaxLength);
        builder.Property(p => p.Hours).HasColumnType("jsonb").HasConversion(h => BookingJson.Write(h), json => BookingJson.ReadHours(json));
        builder.Property(p => p.Form).HasColumnType("jsonb").HasConversion(f => BookingJson.Write(f), json => BookingJson.Read<BookingForm>(json));
        builder.Property(p => p.Version).IsRowVersion();
        builder.HasIndex(p => p.Slug).IsUnique();
        builder.HasIndex(p => p.CalendarId);
        builder.HasOne<Brand>().WithMany().HasForeignKey(p => p.BrandId).OnDelete(DeleteBehavior.SetNull);

        // Without the link the page stays remote-only and offers nothing; it never falls back to storing here.
        builder.HasOne<CalDavLink>().WithMany().HasForeignKey(p => p.RemoteLinkId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Calendar>().WithMany().HasForeignKey(p => p.CalendarId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<BookingBusyCalendar> builder)
    {
        builder.ToTable("booking_page_busy_calendars");
        builder.HasKey(b => new { b.PageId, b.CalendarId });
        builder.HasIndex(b => b.CalendarId);
        builder.HasOne<BookingPage>().WithMany().HasForeignKey(b => b.PageId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Calendar>().WithMany().HasForeignKey(b => b.CalendarId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<BookingPageEvent> builder)
    {
        builder.ToTable("booking_page_events");
        builder.HasKey(e => new { e.PageId, e.EventId });
        builder.HasIndex(e => e.EventId).IsUnique();
        builder.HasOne<BookingPage>().WithMany().HasForeignKey(e => e.PageId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Event>().WithMany().HasForeignKey(e => e.EventId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.ToTable("bookings", t => t.HasCheckConstraint(
            "ck_bookings_remote",
            "remote_href IS NULL OR (event_id IS NULL AND name = '' AND email IS NULL)")); // the guest's data is only in the remote calendar
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.Name).HasMaxLength(Booking.NameMaxLength);
        builder.Property(b => b.Email).HasMaxLength(Booking.EmailMaxLength);
        builder.Property(b => b.Locale).HasMaxLength(Booking.LocaleMaxLength);
        builder.Property(b => b.TimeZone).HasMaxLength(BookingPage.TimeZoneMaxLength);
        builder.Property(b => b.Answers).HasColumnType("jsonb").HasConversion(a => BookingJson.Write(a), json => BookingJson.Read<BookingAnswers>(json));
        builder.Property(b => b.CancelledBy).HasConversion<short?>();
        builder.Property(b => b.Version).IsRowVersion();
        builder.Property(b => b.ClientIp).HasMaxLength(Booking.ClientIpMaxLength);
        builder.HasIndex(b => b.TokenHash).IsUnique();
        builder.HasIndex(b => b.EndUtc).HasFilter("NOT customer");
        builder.HasIndex(b => new { b.ClientIp, b.CreatedAt }).HasFilter("client_ip IS NOT NULL");
        builder.HasIndex(b => new { b.PageId, b.Id });
        builder.Property(b => b.Status).HasConversion<short>();
        builder.Property(b => b.HostMessage).HasMaxLength(Booking.HostMessageMaxLength);
        builder.HasIndex(b => b.EventId).IsUnique().HasFilter("NOT registration");
        builder.HasIndex(b => new { b.EventId, b.RecurrenceId }).HasFilter("registration");
        builder.Property(b => b.RemoteHref).HasMaxLength(CalDavConnection.UrlMaxLength + 100);
        builder.Ignore(b => b.IsRemote);
        builder.HasIndex(b => new { b.RemoteLinkId, b.StartUtc }).HasFilter("remote_link_id IS NOT NULL");
        builder.HasOne<CalDavLink>().WithMany().HasForeignKey(b => b.RemoteLinkId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<BookingPage>().WithMany().HasForeignKey(b => b.PageId).OnDelete(DeleteBehavior.Cascade);

        // A moved event can go with its new calendar; the booking then counts as cancelled.
        builder.HasOne<Event>().WithMany().HasForeignKey(b => b.EventId).OnDelete(DeleteBehavior.SetNull);
    }

    public void Configure(EntityTypeBuilder<BookingFile> builder)
    {
        builder.ToTable("booking_files");
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.FieldKey).HasMaxLength(BookingField.KeyMaxLength);
        builder.Property(f => f.Name).HasMaxLength(BookingFile.NameMaxLength);
        builder.Property(f => f.ContentType).HasMaxLength(100);
        builder.Property(f => f.ProtectedKey).HasMaxLength(1000);
        builder.Ignore(f => f.StorageKey);
        builder.HasIndex(f => f.TokenHash).IsUnique();
        builder.HasIndex(f => f.PageId);
        builder.HasIndex(f => f.BookingId);

        // Not cascade: the row has to outlive them until the object is deleted too.
        builder.HasOne<BookingPage>().WithMany().HasForeignKey(f => f.PageId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Booking>().WithMany().HasForeignKey(f => f.BookingId).OnDelete(DeleteBehavior.SetNull);
    }
}

/// <summary>The JSON columns: field types by their API name, hours as <c>HH:mm</c>.</summary>
internal static class BookingJson
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new FieldTypeConverter() },
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, _options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, _options)!;

    public static string Write(BookingHours hours) => Write(new StoredHours(
        hours.Weekly.ToDictionary(d => (int)d.Key, d => d.Value.Select(Format).ToList()),
        hours.Dates.ToDictionary(d => LocalDatePattern.Iso.Format(d.Date), d => d.Ranges.Select(Format).ToList(), StringComparer.Ordinal)));

    public static BookingHours ReadHours(string json)
    {
        var stored = Read<StoredHours>(json);
        return new BookingHours(
            stored.Weekly.ToDictionary(d => (IsoDayOfWeek)d.Key, d => (IReadOnlyList<MinuteRange>)[.. d.Value.Select(Parse)]),
            [.. stored.Dates.Select(d => new DateHours(LocalDatePattern.Iso.Parse(d.Key).Value, [.. d.Value.Select(Parse)])).OrderBy(d => d.Date)]);
    }

    private static string Format(MinuteRange range) => $"{MinuteRange.Format(range.Start)}-{MinuteRange.Format(range.End)}";

    private static MinuteRange Parse(string text) =>
        text.Length == 11 && MinuteRange.TryParse(text[..5], out var start) && MinuteRange.TryParse(text[6..], out var end)
            ? new MinuteRange(start, end)
            : throw new InvalidOperationException($"Stored opening hours are invalid: {text}.");

    private sealed record StoredHours(Dictionary<int, List<string>> Weekly, Dictionary<string, List<string>> Dates);

    private sealed class FieldTypeConverter : JsonConverter<BookingFieldType>
    {
        public override BookingFieldType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            BookingFieldTypes.TryParse(reader.GetString(), out var type) ? type : throw new JsonException("Unknown booking field type.");

        public override void Write(Utf8JsonWriter writer, BookingFieldType value, JsonSerializerOptions options) =>
            writer.WriteStringValue(BookingFieldTypes.Format(value));
    }
}
