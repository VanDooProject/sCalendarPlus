using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SCalendarPlus.Api.CalDav;
using SCalendarPlus.Api.Hosting;
using SCalendarPlus.Api.RateLimiting;
using SCalendarPlus.Application.Configuration;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Api.Auth;

/// <summary>
/// Cookie sessions for the web app (docs/architecture/api.md §3), issued by ASP.NET Core Identity:
/// <list type="bullet">
/// <item><c>__Host-scal</c> session cookie: HttpOnly, Secure (always, the api sees https through trusted
/// forwarded headers), SameSite=Lax, path <c>/</c>, no domain; sliding expiry of <see cref="SessionLifetime"/>,
/// checked against <c>user_sessions</c> on every request (<see cref="SessionCookieEvents"/>) and against the security
/// stamp every minute.</item>
/// <item><c>__Host-scal-2fa</c>: the short-lived "password verified, second factor pending" cookie of a 2FA login.</item>
/// <item><c>__Host-scal-external</c>: who signed in at Google or Microsoft (<see cref="ExternalLoginEndpoints"/>).</item>
/// <item>Requests with an API token instead of the cookie go to <see cref="ApiTokenAuthenticationHandler"/>.</item>
/// <item>The api never redirects: unauthenticated → 401 <c>unauthenticated</c>, forbidden → 403 problem.</item>
/// </list>
/// </summary>
internal static class AuthenticationSetup
{
    public const string SessionCookieName = "__Host-scal";
    public const string TwoFactorCookieName = "__Host-scal-2fa";
    public const string ExternalCookieName = "__Host-scal-external";

    /// <summary>Picks the cookie or the API token handler per request; sign-in and sign-out stay with the cookie.</summary>
    private const string SelectorScheme = "session-or-api-token";
    public static readonly TimeSpan SessionLifetime = UserSessions.Lifetime.ToTimeSpan();
    public static readonly TimeSpan TwoFactorLoginLifetime = TimeSpan.FromMinutes(5);

    /// <summary>From coming back from Google or Microsoft until it is used; covers the confirmation email.</summary>
    public static readonly TimeSpan ExternalLoginLifetime = TimeSpan.FromHours(1);

    public static IServiceCollection AddApiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var authentication = services.AddAuthentication(options =>
        {
            options.DefaultScheme = IdentityConstants.ApplicationScheme;
            options.DefaultAuthenticateScheme = SelectorScheme;
            options.DefaultChallengeScheme = SelectorScheme;
            options.DefaultForbidScheme = SelectorScheme;
        });
        authentication.AddIdentityCookies();
        authentication.AddExternalLogins(configuration);
        authentication.AddScheme<AuthenticationSchemeOptions, ApiTokenAuthenticationHandler>(RateLimitingSetup.ApiTokenAuthenticationType, null);
        authentication.AddPolicyScheme(SelectorScheme, null, options => options.ForwardDefaultSelector = static context =>
            context.Request.Path.StartsWithSegments(ApiV1.BasePath, StringComparison.OrdinalIgnoreCase) && CsrfProtection.IsTokenRequest(context.Request)
                ? RateLimitingSetup.ApiTokenAuthenticationType
                : IdentityConstants.ApplicationScheme);
        services.AddAppIdentity().AddSignInManager<AppSignInManager>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, CalDavAuthenticationHandler>(CalDavAuthenticationHandler.SchemeName, null);
        services.AddScoped<ExternalLogins>();

        services.ConfigureApplicationCookie(options =>
        {
            ConfigureCookie(options, SessionCookieName);
            options.ExpireTimeSpan = SessionLifetime;
            options.SlidingExpiration = true;
            options.Events.OnSigningIn = SessionCookieEvents.OnSigningInAsync;
            options.Events.OnValidatePrincipal = SessionCookieEvents.OnValidatePrincipalAsync;
        });
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, options =>
        {
            ConfigureCookie(options, TwoFactorCookieName);
            options.ExpireTimeSpan = TwoFactorLoginLifetime;
            options.SlidingExpiration = false;
        });
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, o => ConfigureCookie(o, "__Host-scal-2fa-device"));
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.ExternalScheme, options =>
        {
            ConfigureCookie(options, ExternalCookieName);
            options.ExpireTimeSpan = ExternalLoginLifetime;
            options.SlidingExpiration = false;
        });

        services.AddOptions<IdentityPasskeyOptions>().Configure<IOptions<AppOptions>>((options, app) =>
        {
            var origin = new Uri(app.Value.PublicBaseUrl);
            options.ServerDomain = origin.Host;
            options.UserVerificationRequirement = "required"; // a passkey login skips the second factor
            options.ResidentKeyRequirement = "required"; // the login does not ask for an email address
            options.ValidateOrigin = context => ValueTask.FromResult(
                !context.CrossOrigin && string.Equals(context.Origin, origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
        });

        services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new ScopeRequirement()).Build();
            options.AddPolicy(AuthPolicies.VerifiedEmail, AuthPolicies.BuildVerifiedEmailPolicy());
        });
        services.AddApiTokenScopes();
        services.AddScoped<IAuthorizationHandler, VerifiedEmailHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemAuthorizationResultHandler>();
        return services;
    }

    private static void ConfigureCookie(CookieAuthenticationOptions options, string name)
    {
        options.Cookie.Name = name;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null; // __Host- cookies must not have a Domain attribute

        // An API answers with status codes, never with redirects to login/access-denied pages.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }
}
