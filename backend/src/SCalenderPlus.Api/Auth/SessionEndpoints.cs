using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using SCalenderPlus.Api.Problems;
using SCalenderPlus.Application.Accounts;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Api.Auth;

/// <summary>
/// <c>/api/v1/auth/sessions</c> (docs/architecture/api.md §3.3): where the user is signed in, and signing other
/// browsers out. A revoked session answers <c>401 unauthenticated</c> from its next request on.
/// </summary>
internal static class SessionEndpoints
{
    public static RouteGroupBuilder MapSessionEndpoints(this RouteGroupBuilder auth)
    {
        var sessions = auth.MapGroup("/sessions");

        sessions.MapGet(string.Empty, ListAsync).WithName("ListSessions")
            .WithSummary("The signed-in user's active sessions, most recently used first");
        sessions.MapDelete("/{id:guid}", RevokeAsync).WithName("RevokeSession")
            .WithSummary("End one session (the current one: like logout)");
        sessions.MapPost("/revoke-others", RevokeOthersAsync).WithName("RevokeOtherSessions")
            .WithSummary("Sign out everywhere else: end every session but the current one");

        return sessions;
    }

    private static async Task<Ok<SessionListResponse>> ListAsync(
        ClaimsPrincipal principal,
        HttpContext context,
        UserSessions sessions,
        CancellationToken cancellationToken)
    {
        var current = context.SessionId();
        var items = await sessions.ListAsync(principal.UserId(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new SessionListResponse([.. items.Select(s => new SessionResponse(
            s.Id,
            s.Id == current,
            s.CreatedAt.ToDateTimeOffset(),
            s.LastSeenAt.ToDateTimeOffset(),
            s.Ip?.ToString(),
            s.UserAgent))]));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RevokeAsync(
        Guid id,
        ClaimsPrincipal principal,
        HttpContext context,
        UserSessions sessions,
        SignInManager<AppUser> signIn,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var userId = principal.UserId();
        var ended = await db.InTransactionAsync(async ct =>
        {
            if (!await sessions.EndAsync(id, userId, ct).ConfigureAwait(false))
            {
                return false;
            }

            audit.Record(AccountAuditActions.SessionsRevoked, AccountAuditActions.ResourceType, userId.ToString(), null, new { SessionId = id, Count = 1 }, userId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!ended)
        {
            return ApiProblems.Create(ErrorCodes.NotFound, "There is no such session.");
        }

        if (id == context.SessionId())
        {
            await signIn.SignOutAsync().ConfigureAwait(false);
        }

        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RevokeOthersAsync(
        ClaimsPrincipal principal,
        HttpContext context,
        UserSessions sessions,
        IAppDbContext db,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var userId = principal.UserId();
        await db.InTransactionAsync(async ct =>
        {
            var count = await sessions.EndAllAsync(userId, keep: context.SessionId(), ct).ConfigureAwait(false);
            if (count > 0)
            {
                audit.Record(AccountAuditActions.SessionsRevoked, AccountAuditActions.ResourceType, userId.ToString(), null, new { Count = count }, userId);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return count;
        }, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}

/// <param name="Current">The session of this request.</param>
/// <param name="LastSeenAt">Last request, accurate to about five minutes.</param>
/// <param name="UserAgent">The browser's <c>User-Agent</c> header, as sent.</param>
public sealed record SessionResponse(
    Guid Id,
    bool Current,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    string? IpAddress,
    string? UserAgent);

public sealed record SessionListResponse(IReadOnlyList<SessionResponse> Items);
