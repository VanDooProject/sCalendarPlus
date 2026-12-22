using Microsoft.AspNetCore.Identity;
using SCalendarPlus.Api.Auth;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Application.Errors;

namespace SCalendarPlus.Api.Administration;

/// <summary>
/// Guards every endpoint below <c>/api/v1/admin</c>. The role is read from the database on each request, so taking
/// it away applies at once. Everybody else gets 404, like for any other resource they can't see; an admin
/// without two-factor authentication gets 403 <c>two_factor_required</c>. Only cookie sessions count: API tokens
/// and app passwords never reach the console, whoever owns them.
/// </summary>
internal sealed class AdminEndpointFilter(IUserAdministration users) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var session = http.User.Identity?.AuthenticationType == IdentityConstants.ApplicationScheme;
        var user = session ? await users.FindAsync(http.User.UserId(), http.RequestAborted).ConfigureAwait(false) : null;
        if (user is not { IsAdmin: true, SuspendedAt: null })
        {
            throw new AppException(ErrorCodes.NotFound);
        }

        if (!user.TwoFactorEnabled)
        {
            throw new AppException(ErrorCodes.TwoFactorRequired, "Turn on two-factor authentication to use the admin console.");
        }

        http.Response.Headers.CacheControl = "no-store";
        return await next(context).ConfigureAwait(false);
    }
}
