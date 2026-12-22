using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// Passkeys (WebAuthn, docs/architecture/api.md §3.5): signing in with one (<c>/api/v1/auth/passkeys</c>) and managing
/// one's own (<c>/api/v1/me/passkeys</c>). Both ceremonies have two steps, options and credential; the challenge is kept
/// in the short-lived <c>__Host-scal-2fa</c> cookie in between.
/// </summary>
internal static class PasskeyEndpoints
{
    public const int NameMaxLength = 100;
    public const int MaxPasskeys = 20;

    public static RouteGroupBuilder MapPasskeyLoginEndpoints(this RouteGroupBuilder auth)
    {
        var passkeys = auth.MapGroup("/passkeys");

        passkeys.MapPost("/options", LoginOptionsAsync).WithName("GetPasskeyLoginOptions").AllowAnonymous().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("First step of a passkey login: a challenge for navigator.credentials.get()");
        passkeys.MapPost("/login", LoginAsync).WithName("LoginWithPasskey").AllowAnonymous().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("Sign in with a passkey")
            .WithDescription("Sets the session cookie. A passkey verifies its user on the device, so there is no second factor to enter. Failures (unknown passkey, wrong or expired challenge) are 401 invalid_credentials; a suspended account is 403 account_suspended.");

        return passkeys;
    }

    public static RouteGroupBuilder MapPasskeyEndpoints(this RouteGroupBuilder me)
    {
        var passkeys = me.MapGroup("/passkeys");

        passkeys.MapGet(string.Empty, ListAsync).WithName("ListPasskeys")
            .WithSummary("The signed-in user's passkeys, oldest first");
        passkeys.MapPost("/options", AddOptionsAsync).WithName("GetPasskeyCreationOptions").RequireVerifiedEmail().RequireRateLimiting(RateLimitingSetup.Auth)
            .WithSummary("First step of adding a passkey (confirm with password or code): a challenge for navigator.credentials.create()");
        passkeys.MapPost(string.Empty, AddAsync).WithName("AddPasskey").RequireVerifiedEmail()
            .WithSummary("Add the passkey created with the options")
            .WithDescription("400 validation_failed when the credential does not match the options, or they are older than five minutes.");
        passkeys.MapDelete("/{id}", RemoveAsync).WithName("RemovePasskey")
            .WithSummary("Remove a passkey")
            .WithDescription("409 last_sign_in_method when the account has no password, other passkey or Google/Microsoft login.");

        return passkeys;
    }

    private static async Task<Ok<PasskeyOptionsResponse>> LoginOptionsAsync(SignInManager<AppUser> signIn) =>
        // No user: the browser offers every passkey it has for this site, and the answer says nothing about accounts.
        TypedResults.Ok(Options(await signIn.MakePasskeyRequestOptionsAsync(user: null).ConfigureAwait(false)));

    private static async Task<Results<Ok<LoginResponse>, ValidationProblem, ProblemHttpResult>> LoginAsync(
        PasskeyLoginRequest request,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        if (request.Credential.ValueKind != JsonValueKind.Object)
        {
            return Invalid("credential", "Send the credential as a JSON object.");
        }

        var assertion = await AttemptAsync(() => signIn.PerformPasskeyAssertionAsync(request.Credential.GetRawText())).ConfigureAwait(false);
        if (assertion is not { Succeeded: true })
        {
            return ApiProblems.Create(ErrorCodes.InvalidCredentials, "The passkey was not accepted.");
        }

        // The password lockout does not apply: a passkey cannot be guessed, and its owner should get in even while
        // someone else is guessing the password.
        var user = assertion.User;
        if (!await signIn.CanSignInAsync(user).ConfigureAwait(false))
        {
            audit.Record(AccountAuditActions.LoginFailed, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { Reason = "suspended" }, user.Id);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AuthEndpoints.AccountSuspended();
        }

        await db.InTransactionAsync(async ct =>
        {
            (await users.AddOrUpdatePasskeyAsync(user, assertion.Passkey).ConfigureAwait(false)).EnsureSucceeded(); // signature counter
            await signIn.SignInWithClaimsAsync(user, request.RememberMe, [new Claim("amr", "hwk"), new Claim("amr", "user")]).ConfigureAwait(false);
            audit.Record(AccountAuditActions.LoginSucceeded, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { Method = "passkey" }, user.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new LoginResponse(TwoFactorRequired: false, user.ToMe()));
    }

    private static async Task<Results<Ok<PasskeyListResponse>, UnauthorizedHttpResult>> ListAsync(ClaimsPrincipal principal, UserManager<AppUser> users)
    {
        var user = await users.GetUserAsync(principal).ConfigureAwait(false);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var passkeys = await users.GetPasskeysAsync(user).ConfigureAwait(false);
        return TypedResults.Ok(new PasskeyListResponse([.. passkeys.OrderBy(p => p.CreatedAt).Select(ToResponse)]));
    }

    private static async Task<Results<Ok<PasskeyOptionsResponse>, UnauthorizedHttpResult, ProblemHttpResult>> AddOptionsAsync(
        ReauthenticationRequest request,
        ClaimsPrincipal principal,
        HttpContext context,
        UserManager<AppUser> users,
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

        if (await Reauthentication.ConfirmAsync(context, users, audit, db, user, request, cancellationToken).ConfigureAwait(false) is { } failure)
        {
            return failure;
        }

        if ((await users.GetPasskeysAsync(user).ConfigureAwait(false)).Count >= MaxPasskeys)
        {
            return ApiProblems.Create(ErrorCodes.Conflict, $"An account can have {MaxPasskeys} passkeys. Remove one first.");
        }

        var options = await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id.ToString(),
            Name = user.Email!,
            DisplayName = user.DisplayName,
        }).ConfigureAwait(false);
        return TypedResults.Ok(Options(options));
    }

    private static async Task<Results<Created<PasskeyResponse>, UnauthorizedHttpResult, ValidationProblem>> AddAsync(
        AddPasskeyRequest request,
        ClaimsPrincipal principal,
        UserManager<AppUser> users,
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

        var name = request.Name.Trim();
        if (name.Length == 0)
        {
            return Invalid("name", "Give the passkey a name.");
        }

        if (request.Credential.ValueKind != JsonValueKind.Object)
        {
            return Invalid("credential", "Send the credential as a JSON object.");
        }

        var attestation = await AttemptAsync(() => signIn.PerformPasskeyAttestationAsync(request.Credential.GetRawText())).ConfigureAwait(false);
        if (attestation is not { Succeeded: true } || attestation.UserEntity.Id != user.Id.ToString())
        {
            return Invalid("credential", "The passkey could not be verified. Start again.");
        }

        var passkey = attestation.Passkey;
        passkey.Name = name;
        await db.InTransactionAsync(async ct =>
        {
            (await users.AddOrUpdatePasskeyAsync(user, passkey).ConfigureAwait(false)).EnsureSucceeded();
            audit.Record(AccountAuditActions.PasskeyAdded, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { passkey.Name }, user.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return TypedResults.Created((string?)null, ToResponse(passkey));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RemoveAsync(
        string id,
        ClaimsPrincipal principal,
        UserManager<AppUser> users,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(principal).ConfigureAwait(false);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var passkeys = await users.GetPasskeysAsync(user).ConfigureAwait(false);
        var passkey = passkeys.FirstOrDefault(p => WebEncoders.Base64UrlEncode(p.CredentialId) == id);
        if (passkey is null)
        {
            return ApiProblems.Create(ErrorCodes.NotFound, "There is no such passkey.");
        }

        if (!await SignInMethods.HasAnotherAsync(users, user, passkeysToRemove: 1).ConfigureAwait(false))
        {
            return SignInMethods.LastOne();
        }

        await db.InTransactionAsync(async ct =>
        {
            (await users.RemovePasskeyAsync(user, passkey.CredentialId).ConfigureAwait(false)).EnsureSucceeded();
            audit.Record(AccountAuditActions.PasskeyRemoved, AccountAuditActions.ResourceType, user.Id.ToString(), new { passkey.Name }, null, user.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    /// <summary>Identity throws, instead of failing the result, when no ceremony is pending (expired or missing cookie).</summary>
    private static async Task<T?> AttemptAsync<T>(Func<Task<T>> ceremony)
        where T : class
    {
        try
        {
            return await ceremony().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static PasskeyOptionsResponse Options(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new PasskeyOptionsResponse(document.RootElement.Clone());
    }

    private static PasskeyResponse ToResponse(UserPasskeyInfo passkey) =>
        new(WebEncoders.Base64UrlEncode(passkey.CredentialId), passkey.Name ?? string.Empty, passkey.IsBackedUp, passkey.CreatedAt);

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
