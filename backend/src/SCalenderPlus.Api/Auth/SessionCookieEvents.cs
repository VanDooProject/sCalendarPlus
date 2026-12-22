using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// Ties the session cookie to a row of <c>user_sessions</c> (docs/architecture/api.md §3.3). The row's id is kept in
/// the ticket's properties, not in a claim: Identity rebuilds the claims when it refreshes a sign-in or re-checks
/// the security stamp, but carries the properties over, so the session stays the same one.
/// </summary>
internal static class SessionCookieEvents
{
    private const string SessionIdKey = "scal.sid";

    /// <summary>The id of the session that authenticated this request, if any.</summary>
    public static Guid? SessionId(this HttpContext context) =>
        SessionIdOf(context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties);

    /// <summary>A new sign-in starts a session; a refreshed one keeps its own.</summary>
    public static async Task OnSigningInAsync(CookieSigningInContext context)
    {
        if (SessionIdOf(context.Properties) is not null || UserIdOf(context.Principal) is not { } userId)
        {
            return;
        }

        var http = context.HttpContext;
        var id = await http.RequestServices.GetRequiredService<UserSessions>()
            .StartAsync(userId, http.Connection.RemoteIpAddress, UserAgentOf(http), http.RequestAborted).ConfigureAwait(false);
        context.Properties.Items[SessionIdKey] = id.ToString("D", CultureInfo.InvariantCulture);
    }

    /// <summary>Every request: the session must still exist, then Identity's periodic security-stamp check.</summary>
    public static async Task OnValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        if (SessionIdOf(context.Properties) is not { } id
            || UserIdOf(context.Principal) is not { } userId
            || !await http.RequestServices.GetRequiredService<UserSessions>()
                .ValidateAsync(id, userId, http.Connection.RemoteIpAddress, UserAgentOf(http), http.RequestAborted).ConfigureAwait(false))
        {
            context.RejectPrincipal();
            await http.SignOutAsync(IdentityConstants.ApplicationScheme).ConfigureAwait(false);
            return;
        }

        await SecurityStampValidator.ValidatePrincipalAsync(context).ConfigureAwait(false);
    }

    private static Guid? SessionIdOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(SessionIdKey, out var value) == true && Guid.TryParse(value, out var id) ? id : null;

    private static Guid? UserIdOf(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static string? UserAgentOf(HttpContext context) =>
        context.Request.Headers.UserAgent.ToString() is { Length: > 0 } userAgent ? userAgent : null;
}
