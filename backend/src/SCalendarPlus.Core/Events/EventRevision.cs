using NodaTime;

namespace SCalendarPlus.Core.Events;

/// <summary>Who changed an event (<c>event_revisions.actor_kind</c>, stored as <c>smallint</c>).</summary>
public enum RevisionActorKind : short
{
    /// <summary>A signed-in person.</summary>
    User = 0,

    /// <summary>A job (imports).</summary>
    System = 1,
}

/// <summary>
/// A version of an event's content (<c>event_revisions</c>, data-model.md §4): the state after a change, numbered per
/// event from 1. The first one is written together with the second, from the state before the first change, so events
/// that never change have none. Permissions and the calendar are not content.
/// </summary>
public sealed class EventRevision
{
    /// <summary>How many revisions an event keeps: older ones are dropped with each change.</summary>
    public const int MaxPerEvent = 100;

    public long Id { get; set; }

    public Guid EventId { get; set; }

    public int Revision { get; set; }

    /// <summary>The content as JSON (<c>Application.Events.EventSnapshot</c>).</summary>
    public string Snapshot { get; set; } = string.Empty;

    /// <summary>Null when unknown (the first revision of an event changed before revisions existed) or not a person.</summary>
    public Guid? ActorUserId { get; set; }

    public RevisionActorKind ActorKind { get; set; }

    /// <summary>The revision whose content was restored; null for ordinary changes.</summary>
    public int? RestoredFrom { get; set; }

    public Instant CreatedAt { get; set; }
}
