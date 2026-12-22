using SCalendarPlus.Application.Entitlements;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Core.Entitlements;

namespace SCalendarPlus.Application.WebImport;

/// <summary>Problems of the import use cases.</summary>
public static class ImportErrors
{
    public static AppException SourceNotFound() => new(ErrorCodes.NotFound, "Import source not found.");

    /// <summary>Unknown, or the caller may not approve it: indistinguishable.</summary>
    public static AppException CandidateNotFound() => new(ErrorCodes.NotFound, "Imported entry not found.");

    /// <summary>Somebody else decided on it, or a later run replaced it.</summary>
    public static AppException AlreadyDecided() => new(ErrorCodes.Conflict, "This entry is no longer waiting for approval.");

    public static AppException EventGone() => new(ErrorCodes.Conflict, "The event this entry changes was deleted.");

    public static AppException Paused() => new(ErrorCodes.Conflict, "The import is paused. Resume it first.");

    public static AppException Changed() => new(ErrorCodes.PreconditionFailed, "The import was changed meanwhile. Reload it and try again.");

    public static AppException TooManySources(Plan plan, int max, int used) => new(ErrorCodes.PlanLimitReached, $"This calendar's plan allows {max} imports.", new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["limit"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["key"] = "web_imports", ["max"] = max, ["used"] = used },
        ["plan"] = EntitlementErrors.PlanName(plan),
        ["trialEndsAt"] = null, // the trial does not change this limit
    });

    /// <param name="feature"><c>import_interval</c> or <c>import_auto_publish</c>.</param>
    public static AppException NotInPlan(string feature, string detail) =>
        new(ErrorCodes.FeatureNotInPlan, detail, new Dictionary<string, object?>(StringComparer.Ordinal) { ["feature"] = feature });
}

/// <summary>Audit actions of import sources (resource type <see cref="ResourceType"/>).</summary>
public static class ImportAuditActions
{
    public const string ResourceType = "web_import";

    public const string Created = "web_import.created";
    public const string Updated = "web_import.updated";
    public const string Deleted = "web_import.deleted";
    /// <summary>Prefix of decisions about entries, whose snapshots hold the event's title.</summary>
    public const string EntryPrefix = "web_import.entry.";
    public const string Accepted = "web_import.entry.accepted";
    public const string Rejected = "web_import.entry.rejected";

    /// <summary>A group was deleted and with it its approver entry.</summary>
    public const string ApproverRemovedWithGroup = "web_import.approver.removed_with_group";

    /// <summary>An approver's account was deleted.</summary>
    public const string ApproverRemovedWithUser = "web_import.approver.removed_with_user";
}
