using NodaTime;
using SCalendarPlus.Application.Common;

namespace SCalendarPlus.Application.Administration;

/// <summary>An account in the admin console.</summary>
public sealed record AdminUser(
    Guid Id,
    string Email,
    bool EmailVerified,
    string DisplayName,
    bool TwoFactorEnabled,
    bool IsAdmin,
    Instant CreatedAt,
    Instant? SuspendedAt,
    string? SuspensionReason);

/// <summary>
/// Accounts for the admin console (Identity stays in Infrastructure). Nobody becomes an admin through the api: only
/// the command <c>admin grant &lt;email&gt;</c> on the server does that.
/// </summary>
public interface IUserAdministration
{
    /// <summary>Newest accounts first; <paramref name="search"/> matches parts of email address and name.</summary>
    Task<Page<AdminUser>> SearchAsync(string? search, bool suspendedOnly, PageRequest page, CancellationToken cancellationToken = default);

    Task<AdminUser?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Suspends the account (<paramref name="reason"/>) or lifts the suspension (null) in the current unit of
    /// work. Suspending replaces the security stamp, which ends every session within a minute.
    /// </summary>
    Task SetSuspensionAsync(Guid id, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Accounts, accounts created since <paramref name="since"/>, and suspended accounts.</summary>
    Task<(int Total, int New, int Suspended)> CountAsync(Instant since, CancellationToken cancellationToken = default);
}
