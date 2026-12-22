using NodaTime;

namespace SCalenderPlus.Core.Calendars;

/// <summary>
/// A user's personal event filter (<c>user_event_filters</c>, data-model.md §3): their views show only events with
/// one of these categories. Empty (or no row) = no filter. Never affects anyone else, feeds or permissions.
/// </summary>
public sealed class EventFilter
{
    public const int MaxCategories = 50;

    public Guid UserId { get; set; }

    public IList<string> Categories { get; set; } = [];

    public Instant UpdatedAt { get; set; }
}
