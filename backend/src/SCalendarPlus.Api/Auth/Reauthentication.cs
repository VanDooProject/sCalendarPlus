using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using NodaTime;
using SCalendarPlus.Api.Problems;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Api.Auth;

/// <summary>
/// Confirms sensitive account changes (2FA, sign-in methods) with the password or an authenticator code, so that a
/// stolen session alone cannot make them. An account that has neither (created with Google or Microsoft) confirms by
/// having signed in within <see cref="RecentLogin"/>.
/// </summary>
internal static class Reauthentication
{
    public static readonly Duration RecentLogin = Duration.FromMinutes(10);

    /// <summary>Null when the change is confirmed; otherwise the problem to return.</summary>
    public static Task<ProblemHttpResult?> ConfirmAsync(
        HttpContext context,
        UserManager<AppUser> users,
        IAuditLog audit,
        IAppDbContext db,
        AppUser user,
        ReauthenticationRequest request,
        CancellationToken cancellationToken)
    {
        if (user.PasswordHash is null && !user.TwoFactorEnabled)
        {
            return ConfirmRecentLoginAsync(context, cancellationToken);
        }

        if (string.IsNullOrEmpty(request.Password) == string.IsNullOrEmpty(request.Code))
        {
            return Task.FromResult<ProblemHttpResult?>(ApiProblems.Create(
                ErrorCodes.ValidationFailed,
                "Send either the current password or a current authenticator code.",
                ProfileValidation.Errors("password", "Send either the current password or a current authenticator code.")));
        }

        return ConfirmIdentityAsync(users, audit, db, user, request.Password, request.Code, cancellationToken);
    }

    /// <summary>Null when this session began with a login in the last ten minutes.</summary>
    public static async Task<ProblemHttpResult?> ConfirmRecentLoginAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var sessions = context.RequestServices.GetRequiredService<UserSessions>();
        return context.SessionId() is { } id && await sessions.StartedWithinAsync(id, RecentLogin, cancellationToken).ConfigureAwait(false)
            ? null
            : ApiProblems.Create(ErrorCodes.RecentLoginRequired, "Sign in again, then repeat this within ten minutes.");
    }

    /// <summary>
    /// Checks the password (when given) or else the authenticator code like a login does: a locked-out account is
    /// refused, a wrong value counts towards the lockout (so a stolen session cannot guess the password or codes
    /// beyond the rate limit), a correct one resets the failure count.
    /// </summary>
    public static async Task<ProblemHttpResult?> ConfirmIdentityAsync(
        UserManager<AppUser> users,
        IAuditLog audit,
        IAppDbContext db,
        AppUser user,
        string? password,
        string? code,
        CancellationToken cancellationToken)
    {
        var failed = ApiProblems.Create(ErrorCodes.ReauthenticationFailed, "The password or code is not correct.");
        if (await users.IsLockedOutAsync(user).ConfigureAwait(false))
        {
            return failed;
        }

        var valid = !string.IsNullOrEmpty(password)
            ? await users.CheckPasswordAsync(user, password).ConfigureAwait(false)
            : user.TwoFactorEnabled && await VerifyAuthenticatorCodeAsync(users, user, code).ConfigureAwait(false);
        if (valid)
        {
            await users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
            return null;
        }

        await users.AccessFailedAsync(user).ConfigureAwait(false);
        if (await users.IsLockedOutAsync(user).ConfigureAwait(false))
        {
            audit.Record(AccountAuditActions.LockedOut, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { user.LockoutEnd, Reason = "reauthentication" }, user.Id);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return failed;
    }

    public static Task<bool> VerifyAuthenticatorCodeAsync(UserManager<AppUser> users, AppUser user, string? code)
    {
        var normalized = (code ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return normalized.Length == 0
            ? Task.FromResult(false)
            : users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, normalized);
    }
}
