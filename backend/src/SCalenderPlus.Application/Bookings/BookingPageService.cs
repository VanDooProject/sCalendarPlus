using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Calendars;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Erasures;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Bookings;
using SCalenderPlus.Core.CalDav;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Permissions;
using SCalenderPlus.Core.Time;
using SCalenderPlus.Core.Users;
using Calendar = SCalenderPlus.Core.Calendars.Calendar;

namespace SCalenderPlus.Application.Bookings;

/// <summary>All settings of a booking page (create and full replace).</summary>
/// <param name="Slug">Null: derived from the title on create, unchanged on update.</param>
/// <param name="SlotIntervalMinutes">Null: the duration.</param>
/// <param name="BusyCalendarIds">Additional calendars whose events block slots.</param>
/// <param name="Language">Locale of the texts.</param>
/// <param name="Translations">The page's texts in other locales.</param>
/// <param name="GuestDataDays">Null: the instance's default.</param>
/// <param name="RemoteOnly">Store appointments only in the remote calendar <paramref name="RemoteLinkId"/>.</param>
/// <param name="BrandId">Null: the product's look.</param>
/// <param name="Kind">Counts on create only.</param>
/// <param name="RequiresApproval">Event pages, like <paramref name="MaxAttendees"/> and <paramref name="Waitlist"/>.</param>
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
    IReadOnlyList<Guid>? BusyCalendarIds = null,
    string Language = "en",
    IReadOnlyDictionary<string, BookingPageTexts>? Translations = null,
    bool NameInEvent = false,
    int? GuestDataDays = null,
    string? Controller = null,
    string? PrivacyUrl = null,
    bool RemoteOnly = false,
    Guid? RemoteLinkId = null,
    Guid? BrandId = null,
    BookingPageKind Kind = BookingPageKind.Appointment,
    bool RequiresApproval = false,
    int? MaxAttendees = null,
    bool Waitlist = false);

/// <param name="Files">What fields for files take; null when the instance has no file storage.</param>
public sealed record BookingPageView(BookingPage Page, IReadOnlyList<Guid> BusyCalendarIds, BookingFileOptions? Files);

/// <summary>
/// Booking pages of a calendar (docs/architecture/booking.md). Like share links they open the calendar to the
/// public, so every operation needs <c>manage</c> on it (<see cref="CalendarAction.ManageSharing"/>; level
/// <c>none</c> → 404). Additional busy calendars must be visible (≥ <c>free_busy</c>) to whoever adds them.
/// </summary>
public sealed class BookingPageService(
    IAppDbContext db,
    CalendarAccessLoader calendars,
    AccessFence fence,
    EventQueryService events,
    BookingEvents bookingEvents,
    IOptions<BookingPrivacyOptions> privacy,
    BookingFiles files,
    RegistrationSeats seats,
    IEntitlementService entitlements,
    IAuditLog audit,
    IErasureLog erasures,
    IClock clock)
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
        return await db.InTransactionAsync(async ct =>
        {
            await fence.ForWriteAsync(actorId, calendarId, ct).ConfigureAwait(false);
            var calendar = (await calendars.RequireAsync(actorId, calendarId, CalendarAction.ManageSharing, cancellationToken: ct).ConfigureAwait(false)).Calendar;
            RequireNotFrozen(calendar);

            var now = clock.Now();
            var page = new BookingPage { Id = Guid.CreateVersion7(), Kind = settings.Kind, CalendarId = calendarId, CreatedBy = actorId, CreatedAt = now, UpdatedAt = now };
            Apply(page, settings with { Slug = settings.Slug ?? SuggestSlug(settings.Title), GuestDataDays = settings.GuestDataDays ?? privacy.Value.GuestDataDays });
            await ApplyStorageAsync(actorId, page, settings, ct).ConfigureAwait(false);
            var busy = await BusyCalendarsAsync(actorId, page, page.Kind == BookingPageKind.Event ? [] : settings.BusyCalendarIds ?? [], [], ct).ConfigureAwait(false);
            await db.LockAsync(calendarId, ct).ConfigureAwait(false);
            if (await db.BookingPages.CountAsync(p => p.CalendarId == calendarId, ct).ConfigureAwait(false) >= BookingPage.MaxPagesPerCalendar)
            {
                throw BookingErrors.TooManyPages();
            }

            RequireFiles(page, BookingForm.Empty);
            await RequirePlanAsync(calendar, page, BookingForm.Empty, remoteBefore: false, ct).ConfigureAwait(false);
            await RequireSlugFreeAsync(page, ct).ConfigureAwait(false);
            await ApplyBrandAsync(page, settings.BrandId, calendar, ct).ConfigureAwait(false);
            db.BookingPages.Add(page);
            db.BookingBusyCalendars.AddRange(busy);
            await RecordAsync(BookingAuditActions.PageCreated, calendar, page.Id, null, State(page, busy), ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return View(page, busy);
        }, cancellationToken).ConfigureAwait(false);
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
            var (formBefore, remoteBefore) = (page.Form, page.RemoteOnly);
            Apply(page, settings with { Slug = settings.Slug ?? page.Slug, GuestDataDays = settings.GuestDataDays ?? privacy.Value.GuestDataDays });
            await ApplyStorageAsync(actorId, page, settings, ct).ConfigureAwait(false);
            RequireFiles(page, formBefore);
            await RequirePlanAsync(calendar, page, formBefore, remoteBefore, ct).ConfigureAwait(false);
            await ApplyBrandAsync(page, settings.BrandId, calendar, ct).ConfigureAwait(false);
            var updated = await BusyCalendarsAsync(actorId, page, page.Kind == BookingPageKind.Event ? [] : settings.BusyCalendarIds ?? [], busy, ct).ConfigureAwait(false);
            await RequireSlugFreeAsync(page, ct).ConfigureAwait(false);
            db.BookingBusyCalendars.RemoveRange(busy.Except(updated));
            db.BookingBusyCalendars.AddRange(updated.Except(busy));
            page.UpdatedAt = clock.Now();
            await RecordAsync(BookingAuditActions.PageUpdated, calendar, page.Id, before, State(page, updated), ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            if (page.Kind == BookingPageKind.Event)
            {
                // More places, or no approval any more.
                await seats.PromoteAsync(page, await db.BookingPageEvents.Where(e => e.PageId == page.Id).Select(e => e.EventId).ToListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }

            return View(page, updated);
        }, cancellationToken);
    }

    /// <summary>Deletes the page with its bookings (the guests' answers); the events stay in the calendar, without the guests' data.</summary>
    public async Task DeleteAsync(Guid actorId, Guid pageId, Action<BookingPageView>? precondition = null, CancellationToken cancellationToken = default) =>
        await db.InTransactionAsync(async ct =>
        {
            var (page, busy, calendar) = await LoadAsync(actorId, pageId, forUpdate: true, ct).ConfigureAwait(false);
            precondition?.Invoke(View(page, busy));
            var bookings = await db.Bookings.AsNoTracking().Where(b => b.PageId == pageId && b.EventId != null && !b.Registration).ToDictionaryAsync(b => b.EventId!.Value, ct).ConfigureAwait(false);
            foreach (var ev in await events.WithExceptionsForLifecycleAsync(bookings.Keys, ct).ConfigureAwait(false))
            {
                await bookingEvents.RemoveGuestAsync(ev, bookings[ev.Id], ct).ConfigureAwait(false);
            }

            if (await db.BookingFiles.AnyAsync(f => f.PageId == pageId, ct).ConfigureAwait(false))
            {
                files.CleanUpSoon();
            }

            foreach (var bookingId in await db.Bookings.Where(b => b.PageId == pageId).Select(b => b.Id).ToListAsync(ct).ConfigureAwait(false))
            {
                await erasures.RecordAsync(ErasureKinds.Booking, bookingId, ct).ConfigureAwait(false);
            }

            db.BookingPages.Remove(page);
            await RecordAsync(BookingAuditActions.PageDeleted, calendar, page.Id, State(page, busy), null, ct).ConfigureAwait(false);
            await SaveAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// In a transaction, before a write that depends on the actor's level: holds off changes of their access until the
    /// commit (<see cref="AccessFence"/>). A page never changes its calendar, so it can be read before the lock.
    /// </summary>
    internal async Task FenceAsync(Guid actorId, Guid pageId, CancellationToken cancellationToken)
    {
        var calendarId = await db.BookingPages.Where(p => p.Id == pageId).Select(p => (Guid?)p.CalendarId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.PageNotFound();
        await fence.ForWriteAsync(actorId, calendarId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The remote calendars that can hold appointments: the actor's own live-only links and, with
    /// <paramref name="pageId"/>, the one that page uses.
    /// </summary>
    public async Task<IReadOnlyList<RemoteCalendarChoice>> RemoteCalendarsAsync(Guid actorId, Guid? pageId, CancellationToken cancellationToken = default)
    {
        var current = pageId is { } id ? (await LoadAsync(actorId, id, forUpdate: false, cancellationToken).ConfigureAwait(false)).Page.RemoteLinkId : null;
        return await db.CalDavLinks.AsNoTracking()
            .Where(l => l.Mode == CalDavLinkMode.LiveOnly && (l.Connection!.UserId == actorId || l.Id == current))
            .OrderBy(l => l.Connection!.Name).ThenBy(l => l.Name).ThenBy(l => l.Id)
            .Select(l => new RemoteCalendarChoice(l.Id, l.Name, l.Connection!.Name, l.Connection!.NeedsReconnect))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Where appointments are stored. Only whoever connected a remote calendar can choose it; other managers may keep
    /// it, also when it was disconnected meanwhile, so saving anything else never moves guests' data here.
    /// </summary>
    private async Task ApplyStorageAsync(Guid actorId, BookingPage page, BookingPageSettings settings, CancellationToken cancellationToken)
    {
        if (settings.RemoteOnly && !(page.RemoteOnly && page.RemoteLinkId == settings.RemoteLinkId)
            && !await db.CalDavLinks.AnyAsync(l => l.Id == settings.RemoteLinkId && l.Mode == CalDavLinkMode.LiveOnly && l.Connection!.UserId == actorId, cancellationToken).ConfigureAwait(false))
        {
            throw Validation.Failed("remoteCalendarId", "Pick a calendar of an account you connected for live access.");
        }

        page.RemoteOnly = settings.RemoteOnly;
        page.RemoteLinkId = settings.RemoteOnly ? settings.RemoteLinkId : null;
    }

    /// <summary>The page with its calendar, for managers.</summary>
    /// <param name="forUpdate">Tracked and behind <see cref="FenceAsync"/>: only in a transaction.</param>
    internal async Task<(BookingPage Page, IReadOnlyList<BookingBusyCalendar> Busy, Calendar Calendar)> LoadAsync(Guid actorId, Guid pageId, bool forUpdate, CancellationToken cancellationToken)
    {
        if (forUpdate)
        {
            await FenceAsync(actorId, pageId, cancellationToken).ConfigureAwait(false);
        }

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

    private BookingPageView View(BookingPage page, IEnumerable<BookingBusyCalendar> busy) => new(page, [.. busy.Select(b => b.CalendarId).Order()], files.Enabled ? files.Limits : null);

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

    private static bool IsFile(BookingField field) => field.Type == BookingFieldType.File;

    /// <summary>File fields need a storage (existing ones can stay without) and appointments that are stored here.</summary>
    private void RequireFiles(BookingPage page, BookingForm before)
    {
        for (var i = 0; i < page.Form.Fields.Count; i++)
        {
            var field = page.Form.Fields[i];
            if (IsFile(field) && page.RemoteOnly)
            {
                throw Validation.Failed($"fields[{i}].type", "Pages that store appointments only in a remote calendar cannot take files.");
            }

            if (IsFile(field) && !files.Enabled && !before.Fields.Any(f => IsFile(f) && f.Key == field.Key))
            {
                throw Validation.Failed($"fields[{i}].type", "This instance has no file storage.");
            }
        }
    }

    /// <summary>The plan of the calendar's owner: complex forms and remote-only pages are paid (docs/product/plans.md).</summary>
    private async Task RequirePlanAsync(Calendar calendar, BookingPage page, BookingForm formBefore, bool remoteBefore, CancellationToken cancellationToken)
    {
        var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
        var owner = subject.BillingOwnerId;
        var others = 0;
        if (page.RemoteOnly && !remoteBefore)
        {
            await db.LockAsync(owner, cancellationToken).ConfigureAwait(false); // serializes the count of the plan subject
            var billed = db.CalendarsBilledTo(owner);
            others = await db.BookingPages.CountAsync(p => p.RemoteOnly && p.Id != page.Id && billed.Any(c => c.Id == p.CalendarId), cancellationToken).ConfigureAwait(false);
        }

        var (before, now) = (formBefore.Visible().Fields, page.Form.Visible().Fields);
        await entitlements.EnsureCanSaveBookingPageAsync(
            subject,
            new BookingPageUsage(before.Count, now.Count, before.Count(f => f.ShowIf is not null), now.Count(f => f.ShowIf is not null), remoteBefore, page.RemoteOnly, others, before.Count(IsFile), now.Count(IsFile)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A new choice must be a brand of whoever pays for the calendar; one made before stays, even if the calendar has moved.</summary>
    private async Task ApplyBrandAsync(BookingPage page, Guid? brandId, Calendar calendar, CancellationToken cancellationToken)
    {
        if (brandId is not null && brandId != page.BrandId)
        {
            var subject = await CalendarAudit.PlanSubjectAsync(db, calendar, cancellationToken).ConfigureAwait(false);
            var owner = subject.BillingOwnerId;
            await db.LockAsync(brandId.Value, cancellationToken).ConfigureAwait(false);
            if (!await db.Brands.AnyAsync(b => b.Id == brandId && (b.OwnerUserId == owner || b.OrganizationId == owner), cancellationToken).ConfigureAwait(false))
            {
                throw Validation.Failed("brandId", "Pick a brand of whoever pays for the calendar.");
            }

            var limits = (await entitlements.GetBrandingAsync(subject, cancellationToken).ConfigureAwait(false)).Limits;
            if (limits.PagesPerBrand is { } max && await db.BookingPages.CountAsync(p => p.BrandId == brandId, cancellationToken).ConfigureAwait(false) >= max)
            {
                throw Validation.Failed("brandId", $"{max} booking pages use this brand already, as many as own branding includes.");
            }
        }

        page.BrandId = brandId;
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
        page.NameInEvent,
        page.GuestDataDays,
        page.Controller,
        page.PrivacyUrl,
        page.RemoteOnly,
        page.RemoteLinkId,
        page.BrandId,
        Kind = page.Kind.ToString(),
        page.RequiresApproval,
        page.MaxAttendees,
        page.Waitlist,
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
        if (page.Kind == BookingPageKind.Event)
        {
            // The events have the times; what only makes sense for free times gets neutral values.
            s = s with { DurationMinutes = 60, SlotIntervalMinutes = null, BufferBeforeMinutes = 0, BufferAfterMinutes = 0, MaxPerDay = null, Hours = BookingHours.Empty, BusyCalendarIds = [], DetailsInEvent = false };
            if (s.RemoteOnly)
            {
                throw Validation.Failed("remoteOnly", "Registrations for events are always stored here.");
            }
        }

        page.RequiresApproval = page.Kind == BookingPageKind.Event && s.RequiresApproval;
        page.MaxAttendees = page.Kind == BookingPageKind.Event && s.MaxAttendees is { } attendees ? InRange(attendees, 1, BookingPage.AttendeesLimit, "maxAttendees") : null;
        page.Waitlist = page.Kind == BookingPageKind.Event && s.Waitlist;
        page.Title = EventService.Optional(s.Title ?? string.Empty, BookingPage.TitleMaxLength, "title") ?? throw Validation.Failed("title", "Give the page a title.");
        page.Description = EventService.Optional(s.Description ?? string.Empty, BookingPage.DescriptionMaxLength, "description");
        page.Location = EventService.Optional(s.Location ?? string.Empty, BookingPage.LocationMaxLength, "location");
        page.Language = UserPreferences.SupportedLocales.Contains(s.Language, StringComparer.Ordinal)
            ? s.Language
            : throw Validation.Failed("language", $"Use one of: {string.Join(", ", UserPreferences.SupportedLocales)}.");
        page.Translations = Translated(s.Translations, page.Language, "translations", new BookingPageTexts(), (texts, path) => new BookingPageTexts(
            EventService.Optional(texts.Title ?? string.Empty, BookingPage.TitleMaxLength, $"{path}.title"),
            EventService.Optional(texts.Description ?? string.Empty, BookingPage.DescriptionMaxLength, $"{path}.description"),
            EventService.Optional(texts.Location ?? string.Empty, BookingPage.LocationMaxLength, $"{path}.location")))
            ?? new Dictionary<string, BookingPageTexts>();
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
        page.NameInEvent = s.NameInEvent;
        page.GuestDataDays = InRange(s.GuestDataDays!.Value, BookingPage.MinGuestDataDays, BookingPage.MaxGuestDataDays, "guestDataDays");
        page.Controller = EventService.Optional(s.Controller ?? string.Empty, BookingPage.ControllerMaxLength, "controller");
        page.PrivacyUrl = EventService.Optional(s.PrivacyUrl ?? string.Empty, BookingPage.PrivacyUrlMaxLength, "privacyUrl") is not { } url ? null
            : Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? url
            : throw Validation.Failed("privacyUrl", "Use a full address starting with https://.");
        page.DefaultCountry = string.IsNullOrEmpty(s.DefaultCountry) ? null
            : PostalFormats.Countries.Contains(s.DefaultCountry) ? s.DefaultCountry
            : throw Validation.Failed("defaultCountry", "Use an ISO 3166-1 alpha-2 country code like AT.");
        page.Hours = ValidHours(s.Hours);
        page.Form = ValidForm(s.Form, page.Language);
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

    /// <summary>
    /// Texts in the other supported locales, each checked by <paramref name="valid"/>; entries without any text are
    /// left out, null when none remains.
    /// </summary>
    private static Dictionary<string, T>? Translated<T>(IReadOnlyDictionary<string, T>? translations, string language, string path, T empty, Func<T, string, T> valid)
        where T : class
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (locale, texts) in translations ?? new Dictionary<string, T>())
        {
            if (locale == language || !UserPreferences.SupportedLocales.Contains(locale, StringComparer.Ordinal))
            {
                throw Validation.Failed($"{path}.{locale}", $"Use a language other than the page's: {string.Join(", ", UserPreferences.SupportedLocales)}.");
            }

            if (texts is not null && valid(texts, $"{path}.{locale}") is var checkedTexts && !checkedTexts.Equals(empty))
            {
                result[locale] = checkedTexts;
            }
        }

        return result.Count > 0 ? result : null;
    }

    private static BookingForm ValidForm(BookingForm form, string language)
    {
        if (form.Fields.Count > BookingForm.MaxFields)
        {
            throw Validation.Failed("fields", $"At most {BookingForm.MaxFields} fields.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<BookingField>(form.Fields.Count);
        foreach (var f in form.Fields)
        {
            var path = $"fields[{fields.Count}]";
            fields.Add(ValidField(f, path, keys, language) with { Hidden = f.Hidden, ShowIf = ValidCondition(f.ShowIf, fields, $"{path}.showIf") });
        }

        return new BookingForm(fields);
    }

    /// <summary>Only an earlier select, so the guest has answered it and conditions cannot form a circle.</summary>
    private static BookingCondition? ValidCondition(BookingCondition? condition, List<BookingField> earlier, string path)
    {
        if (condition is null)
        {
            return null;
        }

        var source = earlier.Find(f => f.Key == condition.Field && f.Type == BookingFieldType.Select)
            ?? throw Validation.Failed(path, "Use the key of a select field further up.");
        var options = (condition.Options ?? []).Select(o => o?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        return options.Count > 0 && options.All(o => source.Options!.Any(s => s.Key == o))
            ? new BookingCondition(source.Key, options)
            : throw Validation.Failed(path, "Give at least one option, all of them from the select field.");
    }

    private static BookingOption ValidOption(BookingOption? o, string path, string language)
    {
        if (!BookingField.IsValidKey(o?.Key))
        {
            throw Validation.Failed(path, $"Give each option a key of up to {BookingField.KeyMaxLength} lowercase letters, digits and underscores, starting with a letter.");
        }

        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (locale, label) in o!.Translations ?? new Dictionary<string, string>())
        {
            if (locale == language || !UserPreferences.SupportedLocales.Contains(locale, StringComparer.Ordinal))
            {
                throw Validation.Failed(path, "Translate options to supported languages other than the page's.");
            }

            if (EventService.Optional(label ?? string.Empty, BookingField.OptionMaxLength, path) is { } text)
            {
                translations[locale] = text;
            }
        }

        return new BookingOption(o.Key, o.Label?.Trim() ?? string.Empty, translations.Count > 0 ? translations : null);
    }

    /// <summary>The field with only the constraints its type has.</summary>
    private static BookingField ValidField(BookingField f, string path, HashSet<string> keys, string language)
    {
        if (!BookingField.IsValidKey(f.Key) || !keys.Add(f.Key))
        {
            throw Validation.Failed($"{path}.key", $"Use a unique key of up to {BookingField.KeyMaxLength} lowercase letters, digits and underscores, starting with a letter.");
        }

        var label = EventService.Optional(f.Label ?? string.Empty, BookingField.LabelMaxLength, $"{path}.label") ?? throw Validation.Failed($"{path}.label", "Give the field a label.");
        var valid = new BookingField(f.Key, f.Type, label, f.Required, EventService.Optional(f.Help ?? string.Empty, BookingField.HelpMaxLength, $"{path}.help"))
        {
            Translations = Translated(f.Translations, language, $"{path}.translations", new BookingFieldTexts(), (texts, at) => new BookingFieldTexts(
                EventService.Optional(texts.Label ?? string.Empty, BookingField.LabelMaxLength, $"{at}.label"),
                EventService.Optional(texts.Help ?? string.Empty, BookingField.HelpMaxLength, $"{at}.help"),
                f.Type == BookingFieldType.Text && f.Pattern is not null ? EventService.Optional(texts.PatternMessage ?? string.Empty, BookingField.PatternMessageMaxLength, $"{at}.patternMessage") : null)),
        };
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

                valid = valid with { MinLength = f.MinLength, MaxLength = f.MaxLength };
                if (f.Type != BookingFieldType.Text || string.IsNullOrEmpty(f.Pattern))
                {
                    return valid;
                }

                return f.Pattern.Length <= BookingField.PatternMaxLength && !f.Pattern.Any(char.IsControl) && BookingField.TryPattern(f.Pattern) is not null
                    ? valid with { Pattern = f.Pattern, PatternMessage = EventService.Optional(f.PatternMessage ?? string.Empty, BookingField.PatternMessageMaxLength, $"{path}.patternMessage") }
                    : throw Validation.Failed($"{path}.pattern", $"Use a regular expression of up to {BookingField.PatternMaxLength} characters without look-around and back references.");
            case BookingFieldType.Number:
                return f.Max < f.Min
                    ? throw Validation.Failed($"{path}.max", "The maximum must not be less than the minimum.")
                    : valid with { Min = f.Min, Max = f.Max };
            case BookingFieldType.Select:
                var options = (f.Options ?? []).Select(o => ValidOption(o, $"{path}.options", language)).ToList();
                return options.Count is >= 1 and <= BookingField.MaxOptions
                    && options.All(o => o.Label.Length is >= 1 and <= BookingField.OptionMaxLength)
                    && options.DistinctBy(o => o.Key, StringComparer.Ordinal).Count() == options.Count
                    && options.DistinctBy(o => o.Label, StringComparer.Ordinal).Count() == options.Count
                        ? valid with { Options = options }
                        : throw Validation.Failed($"{path}.options", $"Give 1 to {BookingField.MaxOptions} different options of up to {BookingField.OptionMaxLength} characters.");
            default:
                return valid;
        }
    }
}
