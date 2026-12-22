using System.Text;
using NodaTime;

namespace SCalenderPlus.Core.Bookings;

/// <summary>
/// A file a guest uploaded (<c>booking_files</c>). The encrypted content is in the object storage, the row holds its
/// key. Uploaded before booking: until <see cref="ExpiresAt"/> it waits for a booking that names its token. A row
/// that lost its booking or page is due for deletion, so whatever deletes those also gets rid of the files.
/// </summary>
public sealed class BookingFile
{
    public const int NameMaxLength = 200;

    public Guid Id { get; set; }

    /// <summary>Null once the page was deleted.</summary>
    public Guid? PageId { get; set; }

    /// <summary>Null until booked, and once the booking was deleted.</summary>
    public Guid? BookingId { get; set; }

    /// <summary>The form field it was uploaded for.</summary>
    public string FieldKey { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Recognized from the content, never what the browser claims.</summary>
    public string ContentType { get; set; } = string.Empty;

    public int Size { get; set; }

    /// <summary>The key the content is encrypted with, itself encrypted.</summary>
    public string ProtectedKey { get; set; } = string.Empty;

    /// <summary>SHA-256 of the token the upload answered with.</summary>
    public byte[] TokenHash { get; set; } = [];

    public Instant CreatedAt { get; set; }

    /// <summary>Until when it can be used in a booking; null afterwards.</summary>
    public Instant? ExpiresAt { get; set; }

    /// <summary>Name of the object.</summary>
    public string StorageKey => $"booking/{Id:N}";
}

/// <summary>The kinds of files guests may upload, told by their first bytes.</summary>
public static class BookingFileTypes
{
    public const string Pdf = "application/pdf";
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string WebP = "image/webp";

    public static IReadOnlyList<string> All { get; } = [Pdf, Jpeg, Png, WebP];

    /// <summary>The content type, or null for anything else.</summary>
    public static string? Recognize(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? Pdf
        : content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? Jpeg
        : content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? Png
        : content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8) ? WebP
        : null;

    /// <summary>The guest's file name without path and control characters, ending as its type should (<c>a.exe</c> → <c>a.exe.pdf</c>).</summary>
    public static string SafeName(string? name, string contentType)
    {
        var text = new StringBuilder();
        foreach (var rune in (name ?? string.Empty).Split('/', '\\')[^1].EnumerateRunes())
        {
            // Format characters can make a name read differently (right-to-left override).
            if (!Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format && rune != Rune.ReplacementChar && !"\"<>:|?*".Contains(rune.ToString(), StringComparison.Ordinal))
            {
                text.Append(rune);
            }
        }

        string[] endings = contentType switch
        {
            Pdf => [".pdf"],
            Jpeg => [".jpg", ".jpeg"],
            Png => [".png"],
            _ => [".webp"],
        };
        var safe = text.ToString().Trim().TrimStart('.');
        var ending = endings.FirstOrDefault(e => safe.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        var start = ending is null ? safe : safe[..^ending.Length];
        ending ??= endings[0];
        var room = BookingFile.NameMaxLength - ending.Length;
        if (start.Length > room)
        {
            start = start[..(char.IsHighSurrogate(start[room - 1]) ? room - 1 : room)];
        }

        return (start.Length == 0 ? "file" : start) + ending;
    }
}
