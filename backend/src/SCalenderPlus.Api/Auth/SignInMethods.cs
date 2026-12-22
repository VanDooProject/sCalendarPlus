using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Api.Auth;

/// <summary>The ways into an account: its password, passkeys and Google/Microsoft logins.</summary>
internal static class SignInMethods
{
    /// <summary>Whether the account can still sign in after removing this many of its passkeys and logins.</summary>
    public static async Task<bool> HasAnotherAsync(UserManager<AppUser> users, AppUser user, int passkeysToRemove = 0, int loginsToRemove = 0) =>
        user.PasswordHash is not null
        || (await users.GetPasskeysAsync(user).ConfigureAwait(false)).Count > passkeysToRemove
        || (await users.GetLoginsAsync(user).ConfigureAwait(false)).Count > loginsToRemove;

    public static ProblemHttpResult LastOne() =>
        ApiProblems.Create(ErrorCodes.LastSignInMethod, "This is the only way to sign in to the account. Set a password or add another one first.");

    public static async Task RemovePasskeysAndLoginsAsync(UserManager<AppUser> users, AppUser user)
    {
        foreach (var passkey in await users.GetPasskeysAsync(user).ConfigureAwait(false))
        {
            (await users.RemovePasskeyAsync(user, passkey.CredentialId).ConfigureAwait(false)).EnsureSucceeded();
        }

        foreach (var login in await users.GetLoginsAsync(user).ConfigureAwait(false))
        {
            (await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey).ConfigureAwait(false)).EnsureSucceeded();
        }
    }
}
