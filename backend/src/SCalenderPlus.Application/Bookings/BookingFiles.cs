using System.Buffers.Text;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Events;
using SCalenderPlus.Application.Jobs;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Storage;
using SCalenderPlus.Core.Bookings;

namespace SCalenderPlus.Application.Bookings;

/// <summary>Uploads in booking forms (<c>Booking__Files__*</c>); they also need a file storage.</summary>
public sealed class BookingFileOptions
{
    public const string SectionName = "Booking:Files";

    /// <summary>The largest <see cref="MaxMegabytes"/>; bounds the request.</summary>
    public const int MegabytesLimit = 25;

    /// <summary>Size of one file.</summary>
    [Range(1, MegabytesLimit)]
    public int MaxMegabytes { get; set; } = 5;

    /// <summary>Files per field.</summary>
    [Range(1, 10)]
    public int MaxCount { get; set; } = 3;

    /// <summary>Days after the appointment until its files are deleted, also those of current customers.</summary>
    [Range(1, 1095)]
    public int Days { get; set; } = 14;

    /// <summary>Uploads of one page that wait for their booking; more are refused, so nobody fills the storage.</summary>
    [Range(1, 100_000)]
    public int MaxPendingPerPage { get; set; } = 100;

    public int MaxBytes => MaxMegabytes * 1024 * 1024;
}

/// <summary>What a guest got for an upload; <paramref name="Token"/> is the answer to the field.</summary>
public sealed record UploadedBookingFile(string Token, string Name, int Size);

/// <summary>A file with its content, for managers.</summary>
public sealed record BookingFileContent(string Name, string ContentType, byte[] Content);

/// <summary>
/// Files of guests (docs/architecture/booking.md §3): uploaded before booking, claimed by the booking, encrypted
/// before they reach the storage, deleted some days after the appointment.
/// </summary>
public sealed class BookingFiles(
    IAppDbContext db,
    EventQueryService events,
    IFileStorage storage,
    IFileCipher cipher,
    IJobScheduler jobs,
    IOptions<BookingFileOptions> options,
    IClock clock)
{
    private const int BatchSize = 50;

    /// <summary>Time to fill in the rest of the form.</summary>
    private static readonly Duration _pendingTime = Duration.FromHours(2);

    /// <summary>The form as it can be asked now: without file fields while there is no storage.</summary>
    public BookingForm Usable(BookingForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return storage.Enabled ? form : new BookingForm([.. form.Fields.Where(f => f.Type != BookingFieldType.File)]);
    }

    public bool Enabled => storage.Enabled;

    public BookingFileOptions Limits => options.Value;

    public async Task<UploadedBookingFile> UploadAsync(BookingPage page, string? fieldKey, string? name, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(content);
        if (Usable(page.Form).Visible().Fields.FirstOrDefault(f => f.Key == fieldKey && f.Type == BookingFieldType.File) is not { } field)
        {
            throw Validation.Failed("field", "The form has no such file field.");
        }

        if (content.Length == 0 || content.Length > Limits.MaxBytes)
        {
            throw Validation.Failed("file", $"Use a file of up to {Limits.MaxMegabytes} MB.");
        }

        var type = BookingFileTypes.Recognize(content) ?? throw Validation.Failed("file", "Use a PDF, JPEG, PNG or WebP file.");
        var now = clock.Now();
        if (await db.BookingFiles.CountAsync(f => f.PageId == page.Id && f.BookingId == null, cancellationToken).ConfigureAwait(false) >= Limits.MaxPendingPerPage)
        {
            throw BookingErrors.TooManyFiles();
        }

        var (encrypted, key) = cipher.Encrypt(content);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var file = new BookingFile
        {
            Id = Guid.CreateVersion7(),
            PageId = page.Id,
            FieldKey = field.Key,
            Name = BookingFileTypes.SafeName(name, type),
            ContentType = type,
            Size = content.Length,
            ProtectedKey = key,
            TokenHash = Hash(token),
            CreatedAt = now,
            ExpiresAt = now + _pendingTime,
        };

        // The row first: whatever happens next, the cleanup knows the object.
        db.BookingFiles.Add(file);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await storage.PutAsync(file.StorageKey, encrypted, cancellationToken).ConfigureAwait(false);
        }
        catch (FileStorageException)
        {
            throw BookingErrors.FilesUnavailable();
        }

        return new UploadedBookingFile(token, file.Name, file.Size);
    }

    /// <summary>The uploads that answers name by token, still waiting for a booking of this page.</summary>
    internal async Task<IReadOnlyDictionary<string, BookingFile>> PendingAsync(BookingPage page, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken cancellationToken)
    {
        var tokens = page.Form.Fields.Where(f => f.Type == BookingFieldType.File)
            .SelectMany(f => answers.TryGetValue(f.Key, out var given) ? BookingFormValidator.FileTokens(given) ?? [] : [])
            .Distinct(StringComparer.Ordinal).Take(BookingForm.MaxFields * 10)
            .ToDictionary(t => Convert.ToHexString(Hash(t)), StringComparer.Ordinal);
        if (tokens.Count == 0)
        {
            return new Dictionary<string, BookingFile>();
        }

        var now = clock.Now();
        var hashes = tokens.Keys.Select(Convert.FromHexString).ToList();
        return (await db.BookingFiles.AsNoTracking()
                .Where(f => f.PageId == page.Id && f.BookingId == null && f.ExpiresAt > now && hashes.Contains(f.TokenHash))
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(f => tokens[Convert.ToHexString(f.TokenHash)], StringComparer.Ordinal);
    }

    /// <summary>Gives the answers' files to the (saved) booking, in its transaction; an upload counts only once.</summary>
    internal async Task ClaimAsync(Booking booking, CancellationToken cancellationToken)
    {
        foreach (var answer in booking.Answers.Items.Where(a => a.Files is { Count: > 0 }))
        {
            var ids = answer.Files!.Select(f => f.Id).ToList();
            var now = clock.Now();
            var claimed = await db.BookingFiles.Where(f => ids.Contains(f.Id) && f.BookingId == null && f.PageId == booking.PageId && f.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.BookingId, booking.Id).SetProperty(f => f.ExpiresAt, (Instant?)null), cancellationToken).ConfigureAwait(false);
            if (claimed != ids.Count)
            {
                throw BookingErrors.Invalid(new Dictionary<string, string> { [$"answers.{answer.Key}"] = BookingFormValidator.UploadAgainMessage });
            }
        }
    }

    /// <summary>Which files of these bookings still exist.</summary>
    internal async Task<IReadOnlySet<Guid>> ExistingAsync(IEnumerable<Booking> bookings, CancellationToken cancellationToken)
    {
        var ids = bookings.SelectMany(b => b.Answers.Items).SelectMany(a => a.Files ?? []).Select(f => f.Id).ToList();
        return ids.Count == 0 ? new HashSet<Guid>()
            : (await db.BookingFiles.Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
    }

    /// <summary>The content for a manager; the caller has checked the page.</summary>
    internal async Task<BookingFileContent> DownloadAsync(Guid pageId, Guid bookingId, Guid fileId, CancellationToken cancellationToken)
    {
        var file = await db.BookingFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId && f.BookingId == bookingId && f.PageId == pageId, cancellationToken).ConfigureAwait(false)
            ?? throw BookingErrors.FileNotFound();
        try
        {
            var encrypted = await storage.GetAsync(file.StorageKey, cancellationToken).ConfigureAwait(false) ?? throw BookingErrors.FileNotFound();
            return new BookingFileContent(file.Name, file.ContentType, cipher.Decrypt(encrypted, file.ProtectedKey) ?? throw BookingErrors.FileNotFound());
        }
        catch (FileStorageException)
        {
            throw BookingErrors.FilesUnavailable();
        }
    }

    /// <summary>Runs the cleanup soon, in the current unit of work: a host asked for the deletion.</summary>
    internal void CleanUpSoon() => jobs.Enqueue(BookingRetentionJobHandler.JobType, new BookingRetention());

    /// <summary>
    /// Deletes files whose appointment is long over, whose booking or page is gone, and uploads nobody booked with:
    /// first the object, then the row, so a failing storage is tried again.
    /// </summary>
    public async Task CleanUpAsync(CancellationToken cancellationToken = default)
    {
        if (!storage.Enabled)
        {
            return; // the rows stay for when it is back
        }

        while (true)
        {
            var now = clock.Now();
            var cutoff = now - Duration.FromDays(Limits.Days);
            var due = await db.BookingFiles.AsNoTracking()
                .Where(f => f.PageId == null
                    || (f.BookingId == null && (f.ExpiresAt == null || f.ExpiresAt < now))
                    || db.Bookings.Any(b => b.Id == f.BookingId && b.EndUtc < cutoff))
                .OrderBy(f => f.Id).Take(BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
            var later = await MovedAsync(due, cutoff, cancellationToken).ConfigureAwait(false);
            foreach (var file in due.Where(f => f.BookingId is not { } id || !later.Contains(id)))
            {
                await storage.DeleteAsync(file.StorageKey, cancellationToken).ConfigureAwait(false);
                await db.BookingFiles.Where(f => f.Id == file.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }

            if (due.Count < BatchSize)
            {
                return;
            }
        }
    }

    /// <summary>The bookings whose event was moved and ends later; they take over its time, so they are not found again.</summary>
    private async Task<HashSet<Guid>> MovedAsync(IEnumerable<BookingFile> due, Instant cutoff, CancellationToken cancellationToken)
    {
        var ids = due.Where(f => f.BookingId is not null).Select(f => f.BookingId!.Value).Distinct().ToList();
        var bookings = await db.Bookings.AsNoTracking().Where(b => ids.Contains(b.Id) && b.EventId != null).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byId = (await events.WithExceptionsForLifecycleAsync([.. bookings.Select(b => b.EventId!.Value).Distinct()], cancellationToken).ConfigureAwait(false)).ToDictionary(e => e.Id);
        var moved = new HashSet<Guid>();
        foreach (var booking in bookings)
        {
            if (byId.GetValueOrDefault(booking.EventId!.Value) is { } ev && BookingGuestData.CurrentTime(booking, ev) is { } time && time.End >= cutoff)
            {
                await db.Bookings.Where(b => b.Id == booking.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.StartUtc, time.Start).SetProperty(b => b.EndUtc, time.End), cancellationToken).ConfigureAwait(false);
                moved.Add(booking.Id);
            }
        }

        return moved;
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
