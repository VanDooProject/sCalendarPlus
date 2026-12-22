using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using SCalenderPlus.Application.CalDav;

namespace SCalenderPlus.Api.CalDav;

/// <summary>
/// HTTP Basic with the account's email address and an app password (ical-caldav.md §3.1), for <c>/dav</c> only: the
/// session cookie does not work there, and an app password works nowhere else.
/// </summary>
internal sealed class CalDavAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AppPasswordService passwords) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "CalDavBasic";

    /// <summary>Authorization policy of the CalDAV endpoints.</summary>
    public const string PolicyName = "caldav";

    public static AuthorizationPolicy Policy { get; } = new AuthorizationPolicyBuilder(SchemeName).RequireAuthenticatedUser().Build();

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || header.Parameter is null)
        {
            return AuthenticateResult.NoResult();
        }

        string credentials;
        try
        {
            credentials = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter));
        }
        catch (FormatException)
        {
            return AuthenticateResult.Fail("Malformed credentials.");
        }

        var separator = credentials.IndexOf(':', StringComparison.Ordinal);
        if (separator < 0
            || await passwords.AuthenticateAsync(credentials[..separator], credentials[(separator + 1)..], Context.RequestAborted).ConfigureAwait(false) is not { } userId)
        {
            return AuthenticateResult.Fail("Invalid credentials.");
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = "Basic realm=\"CalDAV\", charset=\"UTF-8\"";
        return Task.CompletedTask;
    }
}
