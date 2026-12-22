namespace SCalendarPlus.Core.Users;

/// <summary>What an <see cref="ApiToken"/> may do (docs/architecture/api.md §3). Scopes only narrow the user's own permissions.</summary>
public static class ApiScopes
{
    public const string AccountRead = "account:read";
    public const string CalendarsRead = "calendars:read";
    public const string CalendarsWrite = "calendars:write";
    public const string EventsRead = "events:read";
    public const string EventsWrite = "events:write";
    public const string GroupsRead = "groups:read";
    public const string GroupsWrite = "groups:write";

    /// <summary>Everything about the user's webhooks. Their messages carry events, so it also gives away what <see cref="EventsRead"/> does.</summary>
    public const string WebhooksWrite = "webhooks:write";

    /// <summary>Every scope a token can have. Scopes of later features (imports) join with their endpoints.</summary>
    public static IReadOnlyList<string> All { get; } =
        [AccountRead, CalendarsRead, CalendarsWrite, EventsRead, EventsWrite, GroupsRead, GroupsWrite, WebhooksWrite];

    /// <summary>Scopes of plans with read-only tokens.</summary>
    public static bool IsReadOnly(string scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.EndsWith(":read", StringComparison.Ordinal);
    }
}
