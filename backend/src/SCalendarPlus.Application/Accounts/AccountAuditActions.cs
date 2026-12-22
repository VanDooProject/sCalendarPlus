namespace SCalendarPlus.Application.Accounts;

/// <summary>
/// Audit actions of security-relevant account events (<c>audit_events.action</c>, resource type
/// <see cref="ResourceType"/>, resource id = user id). Failed logins for unknown emails are only logged
/// (no resource to attach them to, and they would let anyone flood the audit table).
/// </summary>
public static class AccountAuditActions
{
    public const string ResourceType = "user";

    public const string Registered = "user.registered";
    public const string EmailConfirmed = "user.email_confirmed";
    public const string LoginSucceeded = "user.login_succeeded";
    public const string LoginFailed = "user.login_failed";
    public const string LockedOut = "user.locked_out";
    public const string LoggedOut = "user.logged_out";
    public const string PasswordResetRequested = "user.password_reset_requested";
    public const string PasswordReset = "user.password_reset";
    public const string TwoFactorEnabled = "user.two_factor_enabled";
    public const string TwoFactorDisabled = "user.two_factor_disabled";
    public const string RecoveryCodesRegenerated = "user.recovery_codes_regenerated";
    public const string RecoveryCodeRedeemed = "user.recovery_code_redeemed";
    public const string SessionsRevoked = "user.sessions_revoked";
    public const string PasskeyAdded = "user.passkey_added";
    public const string PasskeyRemoved = "user.passkey_removed";
    public const string ExternalLoginAdded = "user.external_login_added";
    public const string ExternalLoginRemoved = "user.external_login_removed";
    public const string ProfileUpdated = "user.profile_updated";
    public const string DataExportRequested = "user.data_export_requested";
    public const string DataExportDownloaded = "user.data_export_downloaded";
    public const string Suspended = "user.suspended";
    public const string Unsuspended = "user.unsuspended";
    public const string AdminGranted = "user.admin_granted";
    public const string AdminRevoked = "user.admin_revoked";
    public const string ApiTokenCreated = "user.api_token_created";
    public const string ApiTokenRevoked = "user.api_token_revoked";
    public const string TelegramLinked = "user.telegram_linked";
    public const string TelegramUnlinked = "user.telegram_unlinked";

    /// <summary>Deletion requested (after: <c>requestedAt</c>, <c>purgeAt</c>); the grace period runs.</summary>
    public const string DeletionRequested = "user.deletion_requested";

    /// <summary>A scheduled deletion was cancelled by the owner.</summary>
    public const string DeletionCancelled = "user.deletion_cancelled";

    /// <summary>The account was purged after the grace period (system; after: what went with it, no personal data).</summary>
    public const string Deleted = "user.deleted";
}
