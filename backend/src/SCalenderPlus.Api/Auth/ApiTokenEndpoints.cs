using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using SCalenderPlus.Api.Hosting;
using SCalenderPlus.Application.Accounts;

namespace SCalenderPlus.Api.Auth;

/// <summary>Body of <c>POST /api-tokens</c>.</summary>
/// <param name="ExpiresInDays">1–366; null: does not expire.</param>
public sealed record CreateApiTokenRequest(string? Name, IReadOnlyList<string>? Scopes, int? ExpiresInDays = null);

/// <param name="Prefix">The start of the token, to recognize it.</param>
/// <param name="LastUsedAt">Accurate to a few minutes.</param>
/// <param name="Disabled">Over the plan's token limit: requests with it are refused.</param>
public sealed record ApiTokenResponse(
    Guid Id,
    string Name,
    string Prefix,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    bool Disabled)
{
    internal static ApiTokenResponse From(ApiTokenView view) => new(
        view.Token.Id,
        view.Token.Name,
        view.Token.Prefix,
        [.. view.Token.Scopes],
        view.Token.CreatedAt.ToDateTimeOffset(),
        view.Token.ExpiresAt?.ToDateTimeOffset(),
        view.Token.LastUsedAt?.ToDateTimeOffset(),
        view.Disabled);
}

public sealed record ApiTokenListResponse(IReadOnlyList<ApiTokenResponse> Items);

/// <param name="Token">The secret; shown only in this response.</param>
public sealed record CreateApiTokenResponse(ApiTokenResponse ApiToken, string Token);

/// <summary>Personal access tokens (docs/architecture/api.md §3.3). Only for sessions: a token cannot create or revoke tokens.</summary>
internal static class ApiTokenEndpoints
{
    public static RouteGroupBuilder MapApiTokenEndpoints(this RouteGroupBuilder v1)
    {
        var tokens = v1.MapGroup("/api-tokens").WithTags("API tokens");
        tokens.MapGet(string.Empty, ListAsync).WithName("ListApiTokens")
            .WithSummary("My usable API tokens (never the secret)")
            .WithDescription("Oldest first, without expired and revoked ones. disabled: over the plan's limit after a downgrade; requests with it get 402 plan_limit_reached.");
        tokens.MapPost(string.Empty, CreateAsync).WithName("CreateApiToken").RequireVerifiedEmail()
            .WithSummary("Create an API token (the secret is shown once)")
            .WithDescription("scopes: account:read, calendars:read, calendars:write, events:read, events:write, groups:read, groups:write, webhooks:write; a write scope does not include read. Scopes only narrow what I may do. expiresInDays: 1–366, or absent for no expiry. Over the plan's limit: 402 plan_limit_reached; write scopes on a read-only plan: 402 feature_not_in_plan.");
        tokens.MapDelete("/{id:guid}", RevokeAsync).WithName("RevokeApiToken")
            .WithSummary("Revoke an API token (idempotent)");
        return tokens;
    }

    private static async Task<Ok<ApiTokenListResponse>> ListAsync(ClaimsPrincipal principal, ApiTokenService tokens, CancellationToken cancellationToken) =>
        TypedResults.Ok(new ApiTokenListResponse([.. (await tokens.ListAsync(principal.UserId(), cancellationToken).ConfigureAwait(false)).Select(ApiTokenResponse.From)]));

    private static async Task<Created<CreateApiTokenResponse>> CreateAsync(
        CreateApiTokenRequest request,
        ClaimsPrincipal principal,
        ApiTokenService tokens,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var created = await tokens.CreateAsync(principal.UserId(), new NewApiToken(request.Name, request.Scopes, request.ExpiresInDays), cancellationToken).ConfigureAwait(false);
        response.Headers.CacheControl = "no-store";
        return TypedResults.Created($"{ApiV1.BasePath}/api-tokens", new CreateApiTokenResponse(ApiTokenResponse.From(new ApiTokenView(created.Token, Disabled: false)), created.Secret));
    }

    private static async Task<NoContent> RevokeAsync(Guid id, ClaimsPrincipal principal, ApiTokenService tokens, CancellationToken cancellationToken)
    {
        await tokens.RevokeAsync(principal.UserId(), id, cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
