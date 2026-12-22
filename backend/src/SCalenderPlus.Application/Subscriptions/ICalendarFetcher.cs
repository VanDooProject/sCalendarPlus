using System.ComponentModel.DataAnnotations;

namespace SCalenderPlus.Application.Subscriptions;

/// <summary>Fetches external calendars (subscribed <c>.ics</c> URLs): conditional, bounded in size and time, public hosts only.</summary>
public interface ICalendarFetcher
{
    /// <param name="etag">Validators of the last content; when the server says it is unchanged, the result is <see cref="CalendarFetchResult.NotModified"/>.</param>
    Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, string? lastModified, CancellationToken cancellationToken = default);
}

/// <summary>Content, "not modified" (neither content nor error) or an error (<see cref="IcsSyncErrors"/>).</summary>
public sealed record CalendarFetchResult
{
    private CalendarFetchResult()
    {
    }

    public static CalendarFetchResult NotModified { get; } = new();

    public string? Content { get; private init; }

    public string? ETag { get; private init; }

    public string? LastModified { get; private init; }

    public string? Error { get; private init; }

    public static CalendarFetchResult Fetched(string content, string? etag = null, string? lastModified = null) =>
        new() { Content = content, ETag = etag, LastModified = lastModified };

    public static CalendarFetchResult Failed(string error) => new() { Error = error };
}

/// <summary>Stable codes of failed fetches and syncs (<c>lastError</c>, <c>reason</c> of <c>ics_fetch_failed</c>; the web app localizes them).</summary>
public static class IcsSyncErrors
{
    public const string Unreachable = "unreachable";
    public const string Timeout = "timeout";
    public const string BlockedAddress = "blocked_address";
    public const string Redirect = "redirect";
    public const string AccessDenied = "access_denied";
    public const string NotFound = "not_found";
    public const string HttpError = "http_error";
    public const string TooLarge = "too_large";
    public const string NotIcs = "not_ics";
    public const string TooManyEvents = "too_many_events";
    public const string TooComplex = "too_complex";

    /// <summary>The calendar is frozen by its plan: nothing is imported until it is not.</summary>
    public const string CalendarFrozen = "calendar_frozen";

    /// <summary>Whoever added the subscription can no longer manage the calendar: it is paused.</summary>
    public const string CreatorLostAccess = "creator_lost_access";
}

/// <summary>Requests to user-supplied URLs (<c>Outbound__*</c>).</summary>
public sealed class OutboundOptions
{
    public const string SectionName = "Outbound";

    /// <summary>
    /// Lets subscriptions reach private addresses and any port. Only for self-hosted instances whose users are all
    /// trusted with the server's network; off by default.
    /// </summary>
    public bool AllowPrivateNetworks { get; set; }
}

/// <summary>Scheduling of subscriptions (<c>Subscriptions__*</c>).</summary>
public sealed class SubscriptionOptions
{
    public const string SectionName = "Subscriptions";

    /// <summary>How often the worker looks for due subscriptions.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromMinutes(1);
}
