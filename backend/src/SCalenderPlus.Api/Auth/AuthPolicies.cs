using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Application.Email;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// Authorization policies. <see cref="VerifiedEmail"/> implements the unverified-account restrictions of
/// docs/architecture/api.md §3: unverified accounts can sign in and use their own calendars, but endpoints that
/// accept email invites or pending shares, invite others, create share links or import sources call
/// <see cref="RequireVerifiedEmail{TBuilder}"/> and answer <c>403 email_not_verified</c>.
/// </summary>
public static class AuthPolicies
{
    public const string VerifiedEmail = "verified-email";

    /// <summary>Signed-in user with a confirmed email address; otherwise 401 / 403 <c>email_not_verified</c>.</summary>
    public static TBuilder RequireVerifiedEmail<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(VerifiedEmail);

    internal static AuthorizationPolicy BuildVerifiedEmailPolicy() =>
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new ScopeRequirement(), new VerifiedEmailRequirement()).Build();
}

internal sealed class VerifiedEmailRequirement : IAuthorizationRequirement;

/// <summary>
/// Reads the confirmation state from the database (not from the cookie), so it applies right after confirming.
/// With <see cref="EmailOptions.Enabled"/> off nobody can confirm, so every signed-in user passes.
/// </summary>
internal sealed class VerifiedEmailHandler(UserManager<AppUser> users, IOptions<EmailOptions> email) : AuthorizationHandler<VerifiedEmailRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, VerifiedEmailRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        if (!email.Value.Enabled)
        {
            context.Succeed(requirement);
            return;
        }

        var user = await users.GetUserAsync(context.User).ConfigureAwait(false);
        if (user is { EmailConfirmed: true })
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary>Turns a failed <see cref="ScopeRequirement"/> or <see cref="VerifiedEmailRequirement"/> into its problem; everything else keeps the default (challenge → 401, forbid → 403).</summary>
internal sealed class ProblemAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(authorizeResult);
        if (authorizeResult.Forbidden && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<ScopeRequirement>().Any() == true)
        {
            var scope = context.GetEndpoint() is { } endpoint ? ApiTokenScopes.ScopeOf(endpoint.Metadata) : null;
            return scope is null
                ? ApiProblems.Create(ErrorCodes.InsufficientPermission, "This operation is not available to API tokens.").ExecuteAsync(context)
                : ApiProblems.Create(
                    ErrorCodes.InsufficientPermission,
                    $"This needs an API token with the scope {scope} (on plans with read-only tokens, write scopes have no effect).",
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["requiredScope"] = scope }).ExecuteAsync(context);
        }

        if (authorizeResult.Forbidden && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<VerifiedEmailRequirement>().Any() == true)
        {
            return ApiProblems.Create(ErrorCodes.EmailNotVerified, "Confirm your email address to use this feature.").ExecuteAsync(context);
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
