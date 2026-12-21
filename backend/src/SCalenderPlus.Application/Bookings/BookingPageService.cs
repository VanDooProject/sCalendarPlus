using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Time;
using Calendar = SCalenderPlus.Core.Calendars.Calendar;

namespace SCalenderPlus.Application.Bookings;

/// <summary>All settings of a booking page (create and full replace).</summary>
/// <param name="Slug">Null: derived from the title on create, unchanged on update.</param>
/// <param name="SlotIntervalMinutes">Null: the duration.</param>
/// <param name="BusyCalendarIds">Additional calendars whose events block slots.</param>
public sealed record BookingPageSettings(
    string Title,
    string TimeZone,
    int DurationMinutes,
    BookingHours Hours,
    BookingForm Form,
    string? Slug = null,
    string? Description = null,
    string? Location = null,
    bool Active = true,
    int? SlotIntervalMinutes = null,
    int BufferBeforeMinutes = 0,
    int BufferAfterMinutes = 0,
    int MinNoticeMinutes = 0,
    int MaxDaysAhead = 60,
    int? MaxPerDay = null,
    bool AllDayEventsBlock = true,
    bool DetailsInEvent = false,
    string? DefaultCountry = null,
    IReadOnlyList<Guid>? BusyCalendarIds = null);

public sealed record BookingPageView(BookingPage Page, IReadOnlyList<Guid> BusyCalendarIds);

/// <summary>
/// Booking pages of a calendar (docs/architecture/booking.md). Like share links they open the calendar to the
/// public, so every operation needs <c>manage</c> on it (<see cref="CalendarAction.ManageSharing"/>; level
/// <c>none</c> → 404). Additional busy calendars must be visible (≥ <c>free_busy</c>) to whoever adds them.
/// </summary>
public sealed class BookingPageService(IAppDbContext db, CalendarAccessLoader calendars, IAuditLog audit, IClock clock)
{
    /// <summary>The pages of the calendars the actor manages, by creation.</summary>
    public async Task<IReadOnlyList<BookingPageView>> ListAsync(Guid actorId, Guid? calendarId, CancellationToken cancellationToken = default)
    {
        var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
        var visible = await calendars.VisibleAsync(principal, calendarId is { } only ? [only] : null, cancellationToken).ConfigureAwait(false);
        var managed = visible.Where(v => AccessPolicy.Check(v.Level, CalendarAction.ManageSharing) == AccessCheck.Allowed).Select(v => v.Calendar.Id).ToList();
        var pages = await db.BookingPages.AsNoTracking().Where(p => managed.Contains(p.CalendarId)).OrderBy(p => p.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = pages.Select(p => p.Id).ToList();
        var busy = (await db.BookingBusyCalendars.AsNoTracking().Where(b => ids.Contains(b.PageId)).ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(b => b.PageId);
        return [.. pages.Select(p => View(p, busy[p.Id]))];
    }

    public async Task<BookingPageView> GetAsync(Guid actorId, Guid pageId, CancellationToken cancellationToken = default)
    {
        var (page, busy, _) = await LoadAsync(actorId, pageId, forUpdate: false, cancellationToken).ConfigureAwait(false);
        return View(page, busy);
    }

    public async Task<BookingPageView> CreateAsync(Guid actorId, Guid calendarId, BookingPageSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var calendar = (await calendars.RequireAsync(actorId, calendarId, CalendarAction.ManageSharing, cancellationToken: cancellationToken).ConfigureAwait(false)).Calendar;
        RequireNotFrozen(calendar);

        var now = clock.Now();
        var page = new BookingPage { Id = Guid.CreateVersion7(), CalendarId = calendarId, CreatedBy = actorId, CreatedAt = now, UpdatedAt = now };
        Apply(page, settings with { Slug = settings.Slug ?? SuggestSlug(settings.Title) });
        var busy = await BusyCalendarsAsync(actorId, page, settings.BusyCalendarIds ?? [], [], cancellationToken).ConfigureAwait(false);

        await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(calendarId, ct).ConfigureAwait(false);
            if (await db.BookingPages.CountAsync(p => p.CalendarId == calendarId, ct).ConfigureAwait(false) >= BookingPage.MaxPagesPerCalendar)
            {
                throw BookingErrors.TooManyPages();
            }

            await RequireSlugFreeAsync(page, ct).ConfigureAwait(false);
            db.BookingPages.Add(page);
            db.BookingBusyCalendars.AddRange(busy);
            await RecordAsync(BookingAuditActions.PageCreated, calendar, page.Id, null, State(page, busy), ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return View(page, busy);
    }

    /// <summary>Replaces all settings; existing appointments keep their time and buffers.</summary>
    /// <param name="precondition">Checks If-Match against the current state (after authorization); throws to refuse.</param>
    public Task<BookingPageView> UpdateAsync(Guid actorId, Guid pageId, BookingPageSettings settings, Action<BookingPageView>? precondition = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return db.InTransactionAsync(async ct =>
        {
            var (page, busy, calendar) = await LoadAsync(actorId, pageId, forUpdate: true, ct).ConfigureAwait(false);
            precondition?.Invoke(View(page, busy));
            RequireNotFrozen(calendar);

            var before = State(page, busy);
            Apply(page, settings with { Slug = settings.Slug ?? page.Slug });
            var updated = await BusyCalendarsAsync(actorId, page, settings.BusyCalendarIds ?? [], busy, ct).ConfigureAwait(false);
            await RequireSlugFreeAsync(page, ct).ConfigureAwait(false);
            db.BookingBusyCalendars.RemoveRange(busy.Except(updated));
            db.BookingBusyCalendars.AddRange(updated.Except(busy));
            page.UpdatedAt = clock.Now();
            await RecordAsync(BookingAuditActions.PageUpdated, calendar, page.Id, before, State(page, updated), ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return View(page, updated);
        }, cancellationToken);
    }

    /// <summary>Deletes the page with its bookings (the guests' answers); the events stay in the calendar.</summary>
    public async Task DeleteAsync(Guid actorId, Guid pageId, Action<BookingPageView>? precondition = null, CancellationToken cancellationToken = default)
    {
        var (page, busy, calendar) = await LoadAsync(actorId, pageId, forUpdate: true, cancellationToken).ConfigureAwait(false);
        precondition?.Invoke(View(page, busy));
        db.BookingPages.Remove(page);
        await RecordAsync(BookingAuditActions.PageDeleted, calendar, page.Id, State(page, busy), null, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task<(BookingPage Page, IReadOnlyList<BookingBusyCalendar> Busy, Calendar Calendar)> LoadAsync(Guid actorId, Guid pageId, bool forUpdate, CancellationToken cancellationToken)
    {
        var pages = forUpdate ? db.BookingPages : db.BookingPages.AsNoTracking();
        var page = await pages.SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.PageNotFound();
        Calendar calendar;
        try
        {
            calendar = (await calendars.RequireAsync(actorId, page.CalendarId, CalendarAction.ManageSharing, cancellationToken: cancellationToken).ConfigureAwait(false)).Calendar;
        }
        catch (AppException e) when (e.Code == ErrorCodes.NotFound)
        {
            throw BookingErrors.PageNotFound(); // same answer as for unknown pages
        }

        var rows = forUpdate ? db.BookingBusyCalendars : db.BookingBusyCalendars.AsNoTracking();
        return (page, await rows.Where(b => b.PageId == pageId).ToListAsync(cancellationToken).ConfigureAwait(false), calendar);
    }

    private static BookingPageView View(BookingPage page, IEnumerable<BookingBusyCalendar> busy) => new(page, [.. busy.Select(b => b.CalendarId).Order()]);

    private static void RequireNotFrozen(Calendar calendar)
    {
        if (calendar.FrozenAt is not null)
        {
            throw CalendarErrors.Frozen();
        }
    }

    /// <summary>The additional calendars: kept ones stay with who added them, new ones must be visible to the actor.</summary>
    private async Task<List<BookingBusyCalendar>> BusyCalendarsAsync(Guid actorId, BookingPage page, IReadOnlyList<Guid> ids, IReadOnlyList<BookingBusyCalendar> current, CancellationToken cancellationToken)
    {
        var wanted = ids.Where(id => id != page.CalendarId).Distinct().ToList();
        if (wanted.Count > BookingPage.MaxBusyCalendars)
        {
            throw Validation.Failed("busyCalendarIds", $"At most {BookingPage.MaxBusyCalendars} additional calendars.");
        }

        var kept = current.Where(b => wanted.Contains(b.CalendarId)).ToList();
        var added = wanted.Except(kept.Select(b => b.CalendarId)).ToList();
        if (added.Count > 0)
        {
            var principal = await calendars.PrincipalAsync(actorId, cancellationToken).ConfigureAwait(false);
            var visible = await calendars.VisibleAsync(principal, added, cancellationToken).ConfigureAwait(false);
            if (visible.Count < added.Count)
            {
                throw Validation.Failed("busyCalendarIds", "Pick calendars you can see.");
            }
        }

        return [.. kept, .. added.Select(id => new BookingBusyCalendar { PageId = page.Id, CalendarId = id, AddedBy = actorId })];
    }

    private async Task RequireSlugFreeAsync(BookingPage page, CancellationToken cancellationToken)
    {
        if (await db.BookingPages.AnyAsync(p => p.Slug == page.Slug && p.Id != page.Id, cancellationToken).ConfigureAwait(false))
        {
            throw Validation.Failed("slug", "This address is already taken.");
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            throw BookingErrors.Changed(); // row version, or a concurrent request took the slug or added the same calendar
        }
    }

    private async Task RecordAsync(string action, Calendar calendar, Guid pageId, object? before, object? after, CancellationToken cancellationToken) =>
        audit.Record(action, BookingAuditActions.PageResourceType, pageId.ToString(), before, after, await CalendarAudit.BillingSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false));

    private static object State(BookingPage page, IEnumerable<BookingBusyCalendar> busy) => new
    {
        page.CalendarId,
        page.Slug,
        page.Title,
        page.Active,
        page.DurationMinutes,
        page.BufferBeforeMinutes,
        page.BufferAfterMinutes,
        page.DetailsInEvent,
        Fields = page.Form.Fields.Select(f => $"{f.Key}:{BookingFieldTypes.Format(f.Type)}").ToList(),
        BusyCalendars = busy.Select(b => b.CalendarId).ToList(),
    };

    /// <summary>A readable address with a random end, so it neither collides nor can be guessed from the title.</summary>
    private static string SuggestSlug(string? title)
    {
        var slug = new StringBuilder();
        foreach (var c in (title ?? string.Empty).ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                slug.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }

            if (slug.Length == 40)
            {
                break;
            }
        }

        var end = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 6);
        return slug.ToString().Trim('-') is { Length: > 0 } start ? $"{start}-{end}" : end;
    }

    private static void Apply(BookingPage page, BookingPageSettings s)
    {
        page.Title = EventService.Optional(s.Title ?? string.Empty, BookingPage.TitleMaxLength, "title") ?? throw Validation.Failed("title", "Give the page a title.");
        page.Description = EventService.Optional(s.Description ?? string.Empty, BookingPage.DescriptionMaxLength, "description");
        page.Location = EventService.Optional(s.Location ?? string.Empty, BookingPage.LocationMaxLength, "location");
        page.Slug = BookingPage.IsValidSlug(s.Slug)
            ? s.Slug!
            : throw Validation.Failed("slug", $"Use {BookingPage.SlugMinLength} to {BookingPage.SlugMaxLength} lowercase letters, digits and single hyphens.");
        page.TimeZone = TimeZoneIds.IsValid(s.TimeZone) && s.TimeZone.Length <= BookingPage.TimeZoneMaxLength ? s.TimeZone : throw EventErrors.TimeZoneInvalid("timeZone", s.TimeZone);
        page.Active = s.Active;
        page.DurationMinutes = InRange(s.DurationMinutes, BookingPage.MinDuration, BookingPage.MaxDuration, "durationMinutes");
        page.SlotIntervalMinutes = InRange(s.SlotIntervalMinutes ?? s.DurationMinutes, BookingPage.MinDuration, BookingPage.MaxDuration, "slotIntervalMinutes");
        page.BufferBeforeMinutes = InRange(s.BufferBeforeMinutes, 0, BookingPage.MaxBuffer, "bufferBeforeMinutes");
        page.BufferAfterMinutes = InRange(s.BufferAfterMinutes, 0, BookingPage.MaxBuffer, "bufferAfterMinutes");
        page.MinNoticeMinutes = InRange(s.MinNoticeMinutes, 0, BookingPage.MaxNotice, "minNoticeMinutes");
        page.MaxDaysAhead = InRange(s.MaxDaysAhead, 1, BookingPage.MaxHorizonDays, "maxDaysAhead");
        page.MaxPerDay = s.MaxPerDay is { } max ? InRange(max, 1, BookingPage.MaxBookingsPerDay, "maxPerDay") : null;
        page.AllDayEventsBlock = s.AllDayEventsBlock;
        page.DetailsInEvent = s.DetailsInEvent;
        page.DefaultCountry = string.IsNullOrEmpty(s.DefaultCountry) ? null
            : PostalFormats.Countries.Contains(s.DefaultCountry) ? s.DefaultCountry
            : throw Validation.Failed("defaultCountry", "Use an ISO 3166-1 alpha-2 country code like AT.");
        page.Hours = ValidHours(s.Hours);
        page.Form = ValidForm(s.Form);
    }

    private static int InRange(int value, int min, int max, string field) =>
        value >= min && value <= max ? value : throw Validation.Failed(field, $"Use {min} to {max}.");

    private static BookingHours ValidHours(BookingHours hours)
    {
        static IReadOnlyList<MinuteRange> Ranges(IReadOnlyList<MinuteRange> ranges, string field) =>
            ranges.Count > BookingHours.MaxRangesPerDay ? throw Validation.Failed(field, $"At most {BookingHours.MaxRangesPerDay} time ranges per day.")
            : ranges.All(r => r.IsValid) ? MinuteRange.Normalize(ranges)
            : throw Validation.Failed(field, "Each range must end after it starts.");

        if (hours.Dates.Count > BookingHours.MaxDates)
        {
            throw Validation.Failed("dateHours", $"At most {BookingHours.MaxDates} dates.");
        }

        if (hours.Dates.DistinctBy(d => d.Date).Count() < hours.Dates.Count)
        {
            throw Validation.Failed("dateHours", "Each date can appear only once.");
        }

        return new BookingHours(
            hours.Weekly.Where(d => d.Value.Count > 0).ToDictionary(d => d.Key, d => Ranges(d.Value, "weeklyHours")),
            [.. hours.Dates.OrderBy(d => d.Date).Select(d => new DateHours(d.Date, Ranges(d.Ranges, "dateHours")))]);
    }

    private static BookingForm ValidForm(BookingForm form)
    {
        if (form.Fields.Count > BookingForm.MaxFields)
        {
            throw Validation.Failed("fields", $"At most {BookingForm.MaxFields} fields.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        return new BookingForm([.. form.Fields.Select((f, i) => ValidField(f, $"fields[{i}]", keys))]);
    }

    /// <summary>The field with only the constraints its type has.</summary>
    private static BookingField ValidField(BookingField f, string path, HashSet<string> keys)
    {
        if (!BookingField.IsValidKey(f.Key) || !keys.Add(f.Key))
        {
            throw Validation.Failed($"{path}.key", $"Use a unique key of up to {BookingField.KeyMaxLength} lowercase letters, digits and underscores, starting with a letter.");
        }

        var label = EventService.Optional(f.Label ?? string.Empty, BookingField.LabelMaxLength, $"{path}.label") ?? throw Validation.Failed($"{path}.label", "Give the field a label.");
        var valid = new BookingField(f.Key, f.Type, label, f.Required, EventService.Optional(f.Help ?? string.Empty, BookingField.HelpMaxLength, $"{path}.help"));
        switch (f.Type)
        {
            case BookingFieldType.Text or BookingFieldType.TextArea:
                var limit = BookingField.LengthLimit(f.Type);
                if (f.MinLength is < 0 || f.MinLength > limit)
                {
                    throw Validation.Failed($"{path}.minLength", $"Use 0 to {limit}.");
                }

                if (f.MaxLength is < 1 || f.MaxLength > limit || f.MaxLength < f.MinLength)
                {
                    throw Validation.Failed($"{path}.maxLength", $"Use 1 to {limit}, not less than the minimum.");
                }

                return valid with { MinLength = f.MinLength, MaxLength = f.MaxLength };
            case BookingFieldType.Number:
                return f.Max < f.Min
                    ? throw Validation.Failed($"{path}.max", "The maximum must not be less than the minimum.")
                    : valid with { Min = f.Min, Max = f.Max };
            case BookingFieldType.Select:
                var options = (f.Options ?? []).Select(o => o?.Trim() ?? string.Empty).ToList();
                return options.Count is >= 1 and <= BookingField.MaxOptions
                    && options.All(o => o.Length is >= 1 and <= BookingField.OptionMaxLength)
                    && options.Distinct(StringComparer.Ordinal).Count() == options.Count
                        ? valid with { Options = options }
                        : throw Validation.Failed($"{path}.options", $"Give 1 to {BookingField.MaxOptions} different options of up to {BookingField.OptionMaxLength} characters.");
            default:
                return valid;
        }
    }
}
