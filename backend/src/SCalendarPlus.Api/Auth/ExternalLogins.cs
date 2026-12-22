using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Auditing;
using SCalendarPlus.Application.CalDav;
using SCalendarPlus.Application.Email;
using SCalendarPlus.Application.Errors;
using SCalendarPlus.Application.Groups;
using SCalendarPlus.Application.Persistence;
using SCalendarPlus.Core.Users;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Api.Auth;

/// <summary>Finds, creates or links the account of a Google/Microsoft login; the rules are in <see cref="ExternalLoginEndpoints"/>.</summary>
internal sealed class ExternalLogins(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    UserSessions sessions,
    IAppDbContext db,
    IAuditLog audit,
    IEmailOutbox outbox,
    AccountEmails emails,
    EmailDomainPolicy domains,
    GroupInviteService invites,
    FeatureFlagService features,
    ApiTokenService apiTokens,
    AppPasswordService appPasswords,
    IOptions<EmailOptions> emailOptions,
    IOptions<SignUpOptions> signUp,
    IClock clock,
    IDataProtectionProvider dataProtection)
{
    // Old spelling on purpose: links already sent by email are protected with this purpose.
    private readonly ITimeLimitedDataProtector _tokens =
        dataProtection.CreateProtector("SCalenderPlus.ExternalLogin.Confirm").ToTimeLimitedDataProtector();

    /// <param name="mailboxConfirmed">The user opened the link sent to the address (<see cref="IsConfirmedBy"/>).</param>
    public Task<ExternalLoginResponse> SignInAsync(
        ExternalIdentity identity, CompleteExternalLoginRequest request, bool mailboxConfirmed, CancellationToken cancellationToken) =>
        db.InTransactionAsync(async ct =>
        {
            var user = await users.FindByLoginAsync(identity.Provider, identity.Subject).ConfigureAwait(false);
            if (user is null)
            {
                var email = identity.Email
                    ?? throw new AppException(ErrorCodes.ExternalEmailMissing, "The login shares no email address, which an account needs.");
                if (domains.IsBlocked(email))
                {
                    throw new AppException(ErrorCodes.EmailDomainNotAllowed, "Sign-up with disposable or blocked email providers is not possible.");
                }

                var existing = await users.FindByEmailAsync(email).ConfigureAwait(false);
                var decided = mailboxConfirmed || (existing is null && identity.EmailProven);
                if (!decided && emailOptions.Value.Enabled)
                {
                    outbox.Queue(emails.ExternalLoginConfirmation(
                        email, identity.DisplayName, request.Locale ?? UserPreferences.DefaultLocale, ProviderName(identity.Provider), CreateToken(identity)));
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    return new ExternalLoginResponse(TwoFactorRequired: false, email, User: null);
                }

                if (!decided && existing is not null)
                {
                    throw new AppException(ErrorCodes.EmailDisabled, "This address has an account. Sign in with its password and link the login in the settings.");
                }

                // Without email on the instance an address stays unconfirmed, as after a sign-up with a password.
                user = existing is null
                    ? await CreateAsync(identity, email, confirmed: decided, request, ct).ConfigureAwait(false)
                    : await ClaimAsync(existing, ct).ConfigureAwait(false);
                await AddAsync(user, identity).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                if (user.EmailConfirmed)
                {
                    await invites.JoinPendingEmailInvitesAsync(user.Id, email, ct).ConfigureAwait(false);
                }
            }

            return await StartSessionAsync(user, identity, request.RememberMe, ct).ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Links the login to the account (saved by the caller).</summary>
    public async Task<UserLoginInfo> AddAsync(AppUser user, ExternalIdentity identity)
    {
        if (await users.FindByLoginAsync(identity.Provider, identity.Subject).ConfigureAwait(false) is not null)
        {
            throw new AppException(ErrorCodes.Conflict, "This login is already linked to an account.");
        }

        if ((await users.GetLoginsAsync(user).ConfigureAwait(false)).Any(l => l.LoginProvider == identity.Provider))
        {
            throw new AppException(ErrorCodes.Conflict, $"The account is already linked to another {ProviderName(identity.Provider)} login. Remove that one first.");
        }

        var login = new UserLoginInfo(identity.Provider, identity.Subject, identity.Email);
        (await users.AddLoginAsync(user, login).ConfigureAwait(false)).EnsureSucceeded();
        audit.Record(AccountAuditActions.ExternalLoginAdded, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { login.LoginProvider }, user.Id);
        return login;
    }

    /// <summary>Whether the emailed token was issued for exactly this login and address, less than an hour ago.</summary>
    public bool IsConfirmedBy(ExternalIdentity identity, string token)
    {
        try
        {
            return JsonSerializer.Deserialize<Confirmation>(_tokens.Unprotect(token)) == Confirmation.Of(identity);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private string CreateToken(ExternalIdentity identity) =>
        _tokens.Protect(JsonSerializer.Serialize(Confirmation.Of(identity)), AuthenticationSetup.ExternalLoginLifetime);

    private async Task<AppUser> CreateAsync(ExternalIdentity identity, string email, bool confirmed, CompleteExternalLoginRequest request, CancellationToken cancellationToken)
    {
        await features.RequireAsync(Features.SignUp, cancellationToken).ConfigureAwait(false);
        if (!signUp.Value.ConsentSatisfiedBy(request.ConsentVersion))
        {
            throw new AppException(ErrorCodes.ConsentRequired, "Creating an account here needs your explicit consent to the current consent text.");
        }

        var consentVersion = string.IsNullOrWhiteSpace(request.ConsentVersion) ? null : request.ConsentVersion;
        var user = new AppUser
        {
            Id = Guid.CreateVersion7(),
            Email = email,
            UserName = email,
            EmailConfirmed = confirmed,
            DisplayName = identity.DisplayName,
            Locale = request.Locale ?? UserPreferences.DefaultLocale,
            TimeZone = request.TimeZone ?? UserPreferences.DefaultTimeZone,
            ConsentVersion = consentVersion,
            ConsentedAt = consentVersion is null ? null : clock.GetCurrentInstant(),
        };
        (await users.CreateAsync(user).ConfigureAwait(false)).EnsureSucceeded();
        audit.Record(AccountAuditActions.Registered, AccountAuditActions.ResourceType, user.Id.ToString(), null, user.ToAuditState(), user.Id);
        return user;
    }

    /// <summary>
    /// The mailbox owner takes the account. If its address was never confirmed, someone else may have registered it:
    /// nothing they set up opens it any more.
    /// </summary>
    private async Task<AppUser> ClaimAsync(AppUser user, CancellationToken cancellationToken)
    {
        if (user.EmailConfirmed)
        {
            return user;
        }

        user.EmailConfirmed = true;
        (await users.RemovePasswordAsync(user).ConfigureAwait(false)).EnsureSucceeded();
        await SignInMethods.RemovePasskeysAndLoginsAsync(users, user).ConfigureAwait(false);
        await sessions.EndAllAsync(user.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        await apiTokens.RevokeAllAsync(user.Id, cancellationToken).ConfigureAwait(false);
        await appPasswords.RevokeAllAsync(user.Id, cancellationToken).ConfigureAwait(false);
        audit.Record(AccountAuditActions.EmailConfirmed, AccountAuditActions.ResourceType, user.Id.ToString(), new { EmailVerified = false }, new { EmailVerified = true }, user.Id);
        return user;
    }

    private async Task<ExternalLoginResponse> StartSessionAsync(AppUser user, ExternalIdentity identity, bool rememberMe, CancellationToken cancellationToken)
    {
        if (!await signIn.CanSignInAsync(user).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.AccountSuspended, "This account is suspended. Contact support.");
        }

        if (user.TwoFactorEnabled)
        {
            var result = await signIn.ExternalLoginSignInAsync(identity.Provider, identity.Subject, rememberMe, bypassTwoFactor: false).ConfigureAwait(false);
            if (!result.RequiresTwoFactor)
            {
                throw new AppException(ErrorCodes.InvalidCredentials, "The account is locked after too many wrong codes. Try again later.");
            }

            await signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
            return new ExternalLoginResponse(TwoFactorRequired: true, ConfirmationSentTo: null, User: null);
        }

        // Without a second factor to guess, a lockout only stems from password guesses and must not keep the owner out.
        await signIn.SignInAsync(user, rememberMe, identity.Provider).ConfigureAwait(false);
        audit.Record(AccountAuditActions.LoginSucceeded, AccountAuditActions.ResourceType, user.Id.ToString(), null, new { Method = identity.Provider }, user.Id);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        return new ExternalLoginResponse(TwoFactorRequired: false, ConfirmationSentTo: null, user.ToMe());
    }

    private static string ProviderName(string provider) => provider == ExternalLoginSetup.Google ? "Google" : "Microsoft";

    private sealed record Confirmation(string Provider, string Subject, string? Email)
    {
        public static Confirmation Of(ExternalIdentity identity) => new(identity.Provider, identity.Subject, identity.Email);
    }
}
