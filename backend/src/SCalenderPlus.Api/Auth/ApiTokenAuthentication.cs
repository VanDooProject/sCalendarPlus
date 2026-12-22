using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Api.RateLimiting;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// <c>Authorization: Bearer scal_pat_…</c> (docs/architecture/api.md §3.3). Runs only for
/// <see cref="CsrfProtection.IsTokenRequest"/> requests below <c>/api</c> (see <see cref="AuthenticationSetup"/>);
/// the identity acts as the token's user, and <see cref="ApiTokenScopes"/> limits it to the token's scopes.
/// </summary>
internal sealed class ApiTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiTokenService tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string ScopeClaim = "scal:scope";

    private AppException? _refusal;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();
        ApiTokenIdentity? token;
        try
        {
            token = await tokens.AuthenticateAsync(secret, Context.RequestAborted).ConfigureAwait(false);
        }
        catch (AppException refusal)
        {
            _refusal = refusal; // expired, or over the plan's limit: the challenge says so
            return AuthenticateResult.Fail(refusal);
        }

        if (token is null)
        {
            return AuthenticateResult.Fail("Unknown or revoked API token.");
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, token.UserId.ToString()),
                new Claim(RateLimitingSetup.TokenIdClaim, token.TokenId.ToString()),
                new Claim(RateLimitingSetup.PlanClaim, EntitlementErrors.PlanName(token.Plan)),
                .. token.Scopes.Select(s => new Claim(ScopeClaim, s)),
            ],
            RateLimitingSetup.ApiTokenAuthenticationType);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var refusal = _refusal ?? new AppException(ErrorCodes.Unauthenticated, "The API token is unknown or was revoked.");
        if (refusal.Code is ErrorCodes.Unauthenticated or ErrorCodes.TokenExpired)
        {
            Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
        }

        return ApiProblems.From(refusal).ExecuteAsync(Context);
    }
}

/// <summary>
/// Which operations API tokens may call. Every operation is closed to tokens until it names a scope with
/// <see cref="RequireScope{TBuilder}"/>, so account security (password, 2FA, tokens themselves) stays with the
/// signed-in session and a forgotten declaration refuses instead of opening. Sessions are not affected.
/// </summary>
internal static class ApiTokenScopes
{
    public static TBuilder RequireScope<TBuilder>(this TBuilder builder, string scope)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new ScopeMetadata(scope));

    /// <summary>The scope an operation needs; null: not available to API tokens.</summary>
    public static string? ScopeOf(IEnumerable<object> metadata) => metadata.OfType<ScopeMetadata>().LastOrDefault()?.Scope;

    public static IServiceCollection AddApiTokenScopes(this IServiceCollection services) =>
        services.AddSingleton<IAuthorizationHandler, ScopeHandler>();

    internal sealed record ScopeMetadata(string Scope);
}

/// <summary>Part of the default policy of <c>/api/v1</c>: an API token needs the operation's scope.</summary>
internal sealed class ScopeRequirement : IAuthorizationRequirement;

internal sealed class ScopeHandler : AuthorizationHandler<ScopeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        var isToken = context.User.Identity?.AuthenticationType == RateLimitingSetup.ApiTokenAuthenticationType;
        var scope = (context.Resource as HttpContext)?.GetEndpoint() is { } endpoint ? ApiTokenScopes.ScopeOf(endpoint.Metadata) : null;
        if (!isToken || (scope is not null && context.User.HasClaim(ApiTokenAuthenticationHandler.ScopeClaim, scope)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
