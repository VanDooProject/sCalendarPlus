using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SCalendarPlus.Core.WebImport;

/// <summary>Text comparison and stable keys of imported entries (docs/architecture/llm-import.md §6).</summary>
public static class ImportText
{
    /// <summary>Titles at least this similar on the same day are possible duplicates.</summary>
    public const double DuplicateSimilarity = 0.6;

    /// <summary>Lowercase, NFKC, letters and digits only, single spaces.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                text.Append(Rune.ToLowerInvariant(rune).ToString());
            }
            else if (text.Length > 0 && text[^1] != ' ')
            {
                text.Append(' ');
            }
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Trigram similarity 0 … 1 of the normalized texts (shared / all trigrams, as PostgreSQL's <c>pg_trgm</c>).</summary>
    public static double Similarity(string? a, string? b)
    {
        var (x, y) = (Trigrams(a), Trigrams(b));
        if (x.Count == 0 || y.Count == 0)
        {
            return 0;
        }

        var shared = x.Count(y.Contains);
        return (double)shared / (x.Count + y.Count - shared);
    }

    public static string Hash(params ReadOnlySpan<string?> parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts))));

    private static HashSet<string> Trigrams(string? value)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in Normalize(value).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var padded = $"  {word} ";
            for (var i = 0; i + 3 <= padded.Length; i++)
            {
                set.Add(padded.Substring(i, 3));
            }
        }

        return set;
    }
}
