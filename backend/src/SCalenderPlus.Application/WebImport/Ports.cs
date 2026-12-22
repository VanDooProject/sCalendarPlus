using NodaTime;

namespace SCalenderPlus.Application.WebImport;

/// <summary>Stable error codes of failed runs (<c>web_import_runs.error</c>); the web app maps them to texts.</summary>
public static class ImportRunErrors
{
    /// <summary>The address cannot be fetched at all: not public, blocked by the operator, or no web address.</summary>
    public const string AddressNotAllowed = "address_not_allowed";
    public const string BlockedByRobots = "blocked_by_robots";
    public const string Unreachable = "unreachable";
    public const string HttpError = "http_error";
    public const string TooLarge = "too_large";
    public const string UnsupportedContent = "unsupported_content";

    /// <summary>The address is an iCalendar file, which is subscribed to instead.</summary>
    public const string IsCalendarFile = "is_calendar_file";

    /// <summary>Nothing readable on the page (often rendered by JavaScript).</summary>
    public const string NoContent = "no_content";
    public const string LlmNotConfigured = "llm_not_configured";
    public const string LlmFailed = "llm_failed";
    public const string QuotaExceeded = "quota_exceeded";
    public const string Internal = "internal";
}

/// <summary>A run failed in a way worth showing to the source's managers.</summary>
public sealed class ImportFailedException : Exception
{
    public ImportFailedException()
        : this(ImportRunErrors.Internal, "The import failed.")
    {
    }

    public ImportFailedException(string message)
        : this(ImportRunErrors.Internal, message)
    {
    }

    public ImportFailedException(string message, Exception innerException)
        : this(ImportRunErrors.Internal, message, innerException)
    {
    }

    public ImportFailedException(string code, string message, Exception? innerException = null)
        : base(message, innerException) => Code = code;

    /// <summary>One of <see cref="ImportRunErrors"/>.</summary>
    public string Code { get; }
}

/// <param name="Content">Null when the server answered 304 (not modified).</param>
/// <param name="FinalUrl">After redirects; relative links resolve against it.</param>
public sealed record WebPage(string? Content, Uri FinalUrl, string? ETag, Instant? LastModified);

/// <summary>Downloads public web pages (safe against requests to internal addresses; respects robots.txt).</summary>
public interface IWebPageFetcher
{
    /// <exception cref="ImportFailedException">The page cannot be fetched.</exception>
    Task<WebPage> FetchAsync(Uri url, string? etag, Instant? lastModified, CancellationToken cancellationToken = default);
}

/// <summary>An entry as read from the page, before validation.</summary>
/// <param name="Start">Local date or date-time (ISO 8601); an offset is converted to the zone.</param>
/// <param name="End">Like <paramref name="Start"/>; for all-day entries the last day (inclusive).</param>
/// <param name="Status"><c>confirmed</c>, <c>cancelled</c> or <c>postponed</c>.</param>
public sealed record ExtractedEvent(
    string? Title,
    string? Start,
    string? End = null,
    bool AllDay = false,
    string? TimeZone = null,
    string? Location = null,
    string? Description = null,
    string? Url = null,
    string? Status = null,
    string? ExternalId = null,
    double Confidence = 1);

/// <param name="Today">Today in the source's zone: dates without a year mean the next such date.</param>
public sealed record ExtractionRequest(string Text, Uri PageUrl, string TimeZone, LocalDate Today, string? Hints);

public sealed record ExtractionResult(IReadOnlyList<ExtractedEvent> Events, bool HasMoreEvents, string Model, long TokensIn, long TokensOut);

/// <summary>Reads events from the text of a web page with a language model.</summary>
public interface ILlmExtractor
{
    /// <exception cref="ImportFailedException">No model is configured, or it gave no usable answer.</exception>
    Task<ExtractionResult> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken = default);
}
