namespace SCalendarPlus.Application.Erasures;

/// <summary>What <see cref="IErasureLog"/> records (<c>erasures.kind</c>; also read by <c>restore.sh</c>).</summary>
public static class ErasureKinds
{
    public const string Account = "account";
    public const string Group = "group";
    public const string Organization = "organization";
    public const string Calendar = "calendar";
    public const string Event = "event";

    /// <summary>A booking whose guest's data was deleted.</summary>
    public const string Booking = "booking";
}

/// <summary>
/// Remembers final deletions by id (no names or addresses), so that they can be repeated after a backup from before
/// the deletion was restored (docs/architecture/data-model.md §11).
/// </summary>
public interface IErasureLog
{
    /// <summary>Writes at once: call it inside the transaction that deletes the subject. Repeating it changes nothing.</summary>
    Task RecordAsync(string kind, Guid subjectId, CancellationToken cancellationToken = default);
}
