using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using SCalendarPlus.Api.Problems;
using SCalendarPlus.Api.RateLimiting;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Users;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Api.Auth;

/// <summary>
/// Login with Google and Microsoft (docs/architecture/api.md §3.6). The browser goes to
/// <c>GET /auth/external/{provider}</c>, signs in there and comes back to the web app with the short-lived
/// <c>__Host-scal-external</c> cookie, which the app then uses in one of two ways: to sign in
/// (<c>POST /auth/external/complete</c>) or to link the login to the signed-in account (<c>POST /me/external-logins</c>).
/// <para>An account is found by the provider's subject id, never by its email address. The first login with an
/// unlinked subject creates an account when the provider vouches for the address and it is free; in every other case the
/// owner of the mailbox decides through a link. The link works only in the browser that holds the matching cookie, so
/// nobody can be talked into linking someone else's login.</para>
/// </summary>
internal static class ExternalLoginEndpoints
{
    /// <summary>Web app route that calls <c>complete</c>.</summary>
    public const string LoginReturnPath = AccountEmails.ExternalLoginPath;

    /// <summary>Web app route that links the login, with <c>?link={provider}</c>.</summary>
    public const string LinkReturnPath = "/settings/security";

    public static RouteGroupBuilder MapExternalLoginEndpoints(this RouteGroupBuilder auth)
    {
        var external = auth.MapGroup("/external");

        external.MapGet("/providers", GetProvidersAsync).WithName("GetExternalLoginProviders").AllowAnonymous()
            .WithSummary("Which of Google and Microsoft can be used to sign in on this instance");
        external.MapGet("/{provider}", ChallengeAsync).AllowAnonymous().ExcludeFromDescription(); // a navigation, not an API call
        external.MapPost("/complete", CompleteAsync).WithName("CompleteExternalLogin").AllowAnonymous().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("Sign in after coming back from Google or Microsoft")
            .WithDescription("Needs the cookie set on the way back (valid one hour, otherwise 400 token_invalid). Creates the account on the first login; when the address needs confirming, sends a link instead (confirmationSentTo). With email turned off, an address that has an account is 409 email_disabled: sign in with the password and link the login in the settings. 422 consent_required when a new account needs consentVersion: ask, then send the request again.");
        external.MapPost("/confirm", ConfirmAsync).WithName("ConfirmExternalLogin").AllowAnonymous().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("Sign in with the link from the confirmation email")
            .WithDescription("Links the login to the account with that address, or creates one. 400 token_invalid when the link expired or was opened in another browser than the login; 409 conflict when the account already has another login of this provider; 422 consent_required as for complete.");

        return external;
    }

    public static RouteGroupBuilder MapMyExternalLoginEndpoints(this RouteGroupBuilder me)
    {
        var logins = me.MapGroup("/external-logins");

        logins.MapGet(string.Empty, ListAsync).WithName("ListExternalLogins")
            .WithSummary("The Google and Microsoft logins of the signed-in user");
        logins.MapPost(string.Empty, LinkAsync).WithName("LinkExternalLogin").RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("Link the Google or Microsoft login just made in this browser (confirm with password or code)")
            .WithDescription("400 token_invalid without such a login (valid one hour); 409 conflict when it belongs to another account, or this one already has a login of the provider.");
        logins.MapDelete("/{provider}", UnlinkAsync).WithName("UnlinkExternalLogin")
            .WithSummary("Remove a Google or Microsoft login")
            .WithDescription("409 last_sign_in_method when the account has no password, passkey or other login.");

        return logins;
    }

    private static async Task<Ok<ExternalLoginProvidersResponse>> GetProvidersAsync(SignInManager<AppUser> signIn) =>
        TypedResults.Ok(new ExternalLoginProvidersResponse(
            [.. (await signIn.GetExternalAuthenticationSchemesAsync().ConfigureAwait(false)).Select(s => s.Name).Order(StringComparer.Ordinal)]));

    private static async Task<Results<ChallengeHttpResult, ProblemHttpResult>> ChallengeAsync(
        string provider,
        string? next,
        bool? remember,
        bool? link,
        ClaimsPrincipal principal,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn)
    {
        var schemes = await signIn.GetExternalAuthenticationSchemesAsync().ConfigureAwait(false);
        if (!schemes.Any(s => s.Name == provider))
        {
            return ApiProblems.Create(ErrorCodes.NotFound, "This login is not available here.");
        }

        // `next` and `remember` only travel along; the web app checks `next` like the one of the password login.
        var returnTo = link == true
            ? QueryHelpers.AddQueryString(LinkReturnPath, "link", provider)
            : QueryHelpers.AddQueryString(LoginReturnPath, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["next"] = string.IsNullOrEmpty(next) ? null : next,
                ["remember"] = remember == true ? "true" : null,
            });
        var properties = signIn.ConfigureExternalAuthenticationProperties(provider, returnTo, link == true ? users.GetUserId(principal) : null);
        return TypedResults.Challenge(properties, [provider]);
    }

    private static async Task<Results<Ok<ExternalLoginResponse>, ValidationProblem, ProblemHttpResult>> CompleteAsync(
        CompleteExternalLoginRequest request,
        ExternalLogins logins,
        SignInManager<AppUser> signIn,
        CancellationToken cancellationToken)
    {
        if (request.Locale is not null && !UserPreferences.IsSupportedLocale(request.Locale))
        {
            return ProfileValidation.LocaleInvalid("locale");
        }

        if (request.TimeZone is not null && !UserPreferences.IsValidTimeZone(request.TimeZone))
        {
            return ProfileValidation.TimeZoneInvalid("timeZone", request.TimeZone);
        }

        return await signIn.GetExternalLoginInfoAsync().ConfigureAwait(false) is { } info
            ? TypedResults.Ok(await logins.SignInAsync(ExternalIdentity.From(info), request, mailboxConfirmed: false, cancellationToken).ConfigureAwait(false))
            : StartAgain();
    }

    private static async Task<Results<Ok<ExternalLoginResponse>, ValidationProblem, ProblemHttpResult>> ConfirmAsync(
        ConfirmExternalLoginRequest request,
        ExternalLogins logins,
        SignInManager<AppUser> signIn,
        CancellationToken cancellationToken)
    {
        if (request.Locale is not null && !UserPreferences.IsSupportedLocale(request.Locale))
        {
            return ProfileValidation.LocaleInvalid("locale");
        }

        if (request.TimeZone is not null && !UserPreferences.IsValidTimeZone(request.TimeZone))
        {
            return ProfileValidation.TimeZoneInvalid("timeZone", request.TimeZone);
        }

        if (await signIn.GetExternalLoginInfoAsync().ConfigureAwait(false) is not { } info)
        {
            return StartAgain();
        }

        var identity = ExternalIdentity.From(info);
        return logins.IsConfirmedBy(identity, request.Token)
            ? TypedResults.Ok(await logins.SignInAsync(identity, request, mailboxConfirmed: true, cancellationToken).ConfigureAwait(false))
            : StartAgain();
    }

    private static async Task<Results<Ok<LinkedLoginListResponse>, UnauthorizedHttpResult>> ListAsync(ClaimsPrincipal principal, UserManager<AppUser> users)
    {
        var user = await users.GetUserAsync(principal).ConfigureAwait(false);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var logins = await users.GetLoginsAsync(user).ConfigureAwait(false);
        return TypedResults.Ok(new LinkedLoginListResponse([.. logins.OrderBy(l => l.LoginProvider, StringComparer.Ordinal).Select(ToResponse)]));
    }

    private static async Task<Results<Created<LinkedLoginResponse>, UnauthorizedHttpResult, ProblemHttpResult>> LinkAsync(
        ReauthenticationRequest request,
        ClaimsPrincipal principal,
        HttpContext context,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        ExternalLogins logins,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(principal).ConfigureAwait(false);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        // Only a login that this user started from the settings (the id is in the cookie's properties).
        if (await signIn.GetExternalLoginInfoAsync(user.Id.ToString()).ConfigureAwait(false) is not { } info)
        {
            return StartAgain();
        }

        if (await Reauthentication.ConfirmAsync(context, users, audit, db, user, request, cancellationToken).ConfigureAwait(false) is { } failure)
        {
            return failure;
        }

        var added = await db.InTransactionAsync(async ct =>
        {
            var login = await logins.AddAsync(user, ExternalIdentity.From(info)).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return login;
        }, cancellationToken).ConfigureAwait(false);
        await context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        return TypedResults.Created((string?)null, ToResponse(added));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> UnlinkAsync(
        string provider,
        ClaimsPrincipal principal,
        HttpContext context,
        UserManager<AppUser> users,
        UserSessions sessions,
        SignInManager<AppUser> signIn,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(principal).ConfigureAwait(false);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var login = (await users.GetLoginsAsync(user).ConfigureAwait(false)).FirstOrDefault(l => l.LoginProvider == provider);
        if (login is null)
        {
            return ApiProblems.Create(ErrorCodes.NotFound, "The account has no such login.");
        }

        if (!await SignInMethods.HasAnotherAsync(users, user, loginsToRemove: 1).ConfigureAwait(false))
        {
            return SignInMethods.LastOne();
        }

        await db.InTransactionAsync(async ct =>
        {
            (await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey).ConfigureAwait(false)).EnsureSucceeded();
            await sessions.EndAllAsync(user.Id, keep: context.SessionId(), ct).ConfigureAwait(false); // as the new security stamp would, but now
            audit.Record(AccountAuditActions.ExternalLoginRemoved, AccountAuditActions.ResourceType, user.Id.ToString(), new { login.LoginProvider }, null, user.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        await signIn.RefreshSignInAsync(user).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static ProblemHttpResult StartAgain() =>
        ApiProblems.Create(ErrorCodes.TokenInvalid, "This login has expired or was started in another browser. Start again.");

    private static LinkedLoginResponse ToResponse(UserLoginInfo login) => new(login.LoginProvider, login.ProviderDisplayName);
}
