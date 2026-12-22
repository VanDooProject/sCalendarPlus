using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;
using SCalenderPlus.Application.Configuration;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// Sign-in with Google and Microsoft over OpenID Connect (<c>Auth__External__Google__ClientId</c>/<c>ClientSecret</c>,
/// <c>Auth__External__Microsoft__…</c>). A provider exists only when both values are set, so self-hosted instances have
/// none. The scheme name (<see cref="Google"/>, <see cref="Microsoft"/>) is what <c>user_logins.login_provider</c>
/// stores.
/// <para>Only identity scopes are requested and no provider token is kept. Access to calendars would be a separate
/// consent on the same app registration.</para>
/// </summary>
internal static partial class ExternalLoginSetup
{
    public const string SectionName = "Auth:External";
    public const string Google = "google";
    public const string Microsoft = "microsoft";

    /// <summary>Added to the return address when the provider reports an error or the user cancelled.</summary>
    public const string ErrorParameter = "error";

    private const string GoogleAuthority = "https://accounts.google.com";
    private const string MicrosoftHost = "https://login.microsoftonline.com/";

    public static string CallbackPath(string provider) => $"/api/v1/auth/external/{provider}/callback";

    public static void AddExternalLogins(this AuthenticationBuilder authentication, IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        AddProvider(authentication, section.GetSection("Google"), Google, "Google", GoogleAuthority, _ => { });

        // "common": work, school and personal accounts. Its metadata has a placeholder for the tenant in the issuer.
        AddProvider(authentication, section.GetSection("Microsoft"), Microsoft, "Microsoft", MicrosoftHost + "common/v2.0", parameters =>
        {
            parameters.IssuerValidator = ValidateMicrosoftIssuer;
            parameters.EnableAadSigningKeyIssuerValidation();
        });
    }

    private static void AddProvider(
        AuthenticationBuilder authentication,
        IConfigurationSection settings,
        string scheme,
        string displayName,
        string authority,
        Action<TokenValidationParameters> validation)
    {
        var clientId = settings["ClientId"];
        var clientSecret = settings["ClientSecret"];
        if (string.IsNullOrWhiteSpace(clientId) && string.IsNullOrWhiteSpace(clientSecret))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            throw new InvalidOperationException($"{settings.Path}: set both ClientId and ClientSecret, or neither to turn this login off.");
        }

        authentication.AddOpenIdConnect(scheme, displayName, options =>
        {
            options.SignInScheme = IdentityConstants.ExternalScheme;
            options.Authority = authority;
            options.ClientId = clientId.Trim();
            options.ClientSecret = clientSecret.Trim();
            options.CallbackPath = CallbackPath(scheme);
            options.ResponseType = OpenIdConnectResponseType.Code;

            // The provider returns with a plain navigation, so the cookies of the attempt can stay SameSite=Lax.
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;

            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("email");
            options.Scope.Add("profile");
            options.MapInboundClaims = false;
            options.SaveTokens = false;
            validation(options.TokenValidationParameters);
            options.Events.OnRedirectToIdentityProvider = OnRedirectAsync;
            options.Events.OnRemoteFailure = OnFailureAsync;
        });
    }

    private static Task OnRedirectAsync(RedirectContext context)
    {
        // The registered address, however the request reached the api.
        var app = context.HttpContext.RequestServices.GetRequiredService<IOptions<AppOptions>>().Value;
        context.ProtocolMessage.RedirectUri = app.PublicBaseUrl.TrimEnd('/') + context.Options.CallbackPath;
        context.ProtocolMessage.Prompt = "select_account"; // people have several, and logging out here does not log out there
        return Task.CompletedTask;
    }

    private static Task OnFailureAsync(RemoteFailureContext context)
    {
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<AuthLog>>();
        LogFailure(logger, context.Scheme.Name, context.Failure);
        context.Response.Redirect(QueryHelpers.AddQueryString(
            context.Properties?.RedirectUri ?? ExternalLoginEndpoints.LoginReturnPath, ErrorParameter, "failed"));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>The issuer of a Microsoft token names the tenant of its <c>tid</c> claim.</summary>
    private static string ValidateMicrosoftIssuer(string issuer, SecurityToken token, TokenValidationParameters parameters) =>
        token is JsonWebToken jwt
        && jwt.TryGetPayloadValue<string>("tid", out var tenant)
        && Guid.TryParseExact(tenant, "D", out _)
        && string.Equals(issuer, $"{MicrosoftHost}{tenant}/v2.0", StringComparison.Ordinal)
            ? issuer
            : throw new SecurityTokenInvalidIssuerException("The issuer is not the Microsoft tenant of the token.") { InvalidIssuer = issuer };

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Login with {Provider} failed or was cancelled.")]
    private static partial void LogFailure(ILogger logger, string provider, Exception? exception);
}
