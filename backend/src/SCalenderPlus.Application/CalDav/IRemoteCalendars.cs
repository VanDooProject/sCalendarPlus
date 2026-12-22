using NodaTime;

namespace SCalenderPlus.Application.CalDav;

/// <summary>
/// Direct access to a linked remote calendar without a local copy, for booking pages. Every call goes to the server
/// and takes at most <see cref="RemoteCalendars.TimeLimit"/>. Neither logs nor exceptions contain event content.
/// </summary>
public interface IRemoteCalendars
{
    /// <summary>The times in which the calendar's owner is busy: recurrences expanded, cancelled and free events left out.</summary>
    /// <exception cref="RemoteCalendarUnreachableException">No usable answer in time.</exception>
    /// <exception cref="RemoteCalendarAccessDeniedException">The server refused the sign-in or the calendar is gone.</exception>
    Task<RemoteBusyTimes> BusyAsync(Guid linkId, Instant windowStart, Instant windowEnd, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an event. The address is derived from <see cref="RemoteEvent.Uid"/>, and an event that is already there
    /// is left alone and counts as created: repeating a call after a timeout is safe.
    /// </summary>
    Task<RemoteEventReference> CreateAsync(Guid linkId, RemoteEvent source, CancellationToken cancellationToken = default);

    /// <returns>The event as it is now, or null when it is gone.</returns>
    Task<RemoteEvent?> GetAsync(Guid linkId, string href, CancellationToken cancellationToken = default);

    /// <summary>Deletes an event; one that is already gone counts as deleted.</summary>
    Task DeleteAsync(Guid linkId, string href, CancellationToken cancellationToken = default);
}

/// <param name="IsComplete">False when the server sent events that could not be read or were too many: more times may be busy.</param>
public sealed record RemoteBusyTimes(IReadOnlyList<RemoteBusyTime> Items, bool IsComplete);

/// <summary>One busy occurrence: instants for timed events, dates (end exclusive) for all-day events.</summary>
public sealed record RemoteBusyTime(string Uid, Instant? Start, Instant? End, LocalDate? StartDate = null, LocalDate? EndDate = null);

/// <summary>A single event with times; <paramref name="ETag"/> and <paramref name="Cancelled"/> only matter when reading.</summary>
public sealed record RemoteEvent(string Uid, string Title, string? Description, string? Location, Instant Start, Instant End, bool Cancelled = false, string? ETag = null);

/// <param name="ETag">Null when the server does not tell it (it may store something else than was sent).</param>
public sealed record RemoteEventReference(string Href, string? ETag);

/// <summary>The external server gave no usable answer: down, too slow, wrong address, or an unexpected error.</summary>
public sealed class RemoteCalendarUnreachableException : Exception
{
    public RemoteCalendarUnreachableException()
        : this(CalDavErrors.Unreachable)
    {
    }

    /// <param name="message">One of <see cref="CalDavErrors"/>.</param>
    public RemoteCalendarUnreachableException(string message)
        : base(message)
    {
    }

    public RemoteCalendarUnreachableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The external server refused the sign-in or the access: the user must reconnect.</summary>
public sealed class RemoteCalendarAccessDeniedException : Exception
{
    public RemoteCalendarAccessDeniedException()
        : this(CalDavErrors.AccessDenied)
    {
    }

    public RemoteCalendarAccessDeniedException(string message)
        : base(message)
    {
    }

    public RemoteCalendarAccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Stable codes of failed CalDAV connections and syncs (the web app localizes them).</summary>
public static class CalDavErrors
{
    public const string Unreachable = "unreachable";
    public const string Timeout = "timeout";
    public const string BlockedAddress = "blocked_address";
    public const string Redirect = "redirect";
    public const string AccessDenied = "access_denied";

    /// <summary>The sign-in works, but not for this calendar.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>The server answered, but not like a CalDAV server, or it reports an error.</summary>
    public const string HttpError = "http_error";
    public const string TooLarge = "too_large";
    public const string NotCalDav = "not_caldav";

    /// <summary>The remote calendar no longer exists.</summary>
    public const string CalendarGone = "calendar_gone";

    /// <summary>The local calendar is frozen by its plan.</summary>
    public const string CalendarFrozen = "calendar_frozen";

    /// <summary>The user can no longer manage the local calendar.</summary>
    public const string LostAccess = "lost_access";

    /// <summary>Two-way sync is not part of the plan of the local calendar's owner: remote changes still arrive.</summary>
    public const string PlanReadOnly = "plan_read_only";

    /// <summary>Suspiciously many events disappeared remotely; the user must confirm.</summary>
    public const string ManyDeletions = "many_deletions";
}
