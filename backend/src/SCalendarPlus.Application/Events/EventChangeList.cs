using SCalendarPlus.Core.Events;

namespace SCalendarPlus.Application.Events;

public enum EventChangeKind
{
    Added,
    Changed,

    /// <summary>Cancelled or deleted.</summary>
    Removed,
}

/// <summary>A change of an event the user may read.</summary>
/// <param name="Times">Of the next occurrence for a series.</param>
public sealed record EventChange(EventChangeKind Kind, string Title, EventTimes Times, bool Repeats, string CalendarName);

/// <param name="Truncated">More than <see cref="EventQueryService.MaxChanges"/> events changed; the others are missing.</param>
public sealed record EventChangeList(IReadOnlyList<EventChange> Items, bool Truncated);
