using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Entitlements;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.Entitlements;
using SCalenderPlus.Core.Users;

namespace SCalenderPlus.Application.Accounts;

/// <param name="ExpiresInDays">1–366; null: does not expire.</param>
public sealed record NewApiToken(string? Name, IReadOnlyList<string>? Scopes, int? ExpiresInDays);

/// <param name="Secret">The token itself, shown only now.</param>
public sealed record CreatedApiToken(ApiToken Token, string Secret);

/// <param name="Disabled">Over the plan's token limit (after a downgrade): requests with it are refused until it fits again.</param>
public sealed record ApiTokenView(ApiToken Token, bool Disabled);

/// <summary>What a presented token is good for.</summary>
/// <param name="Scopes">The token's scopes as far as the plan allows them.</param>
public sealed record ApiTokenIdentity(Guid TokenId, Guid UserId, Plan Plan, IReadOnlyList<string> Scopes);

/// <summary>
/// Personal access tokens (docs/architecture/api.md §3.3). Limits follow the user's current plan on every use, so
/// a downgrade needs no change of stored tokens: over the limit the newest ones are refused, and with
/// <see cref="PlanLimitValues.ReadOnlyApiTokens"/> write scopes are ignored.
/// </summary>
public sealed class ApiTokenService(IAppDbContext db, IUserDirectory users, IAuditLog audit, IEntitlementService entitlements, IClock clock)
{
    private static readonly Duration _lastUsedPrecision = Duration.FromMinutes(5);

    /// <summary>The user's usable tokens, oldest first.</summary>
    public async Task<IReadOnlyList<ApiTokenView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var limits = (await entitlements.GetAsync(userId, cancellationToken).ConfigureAwait(false)).Limits;
        var tokens = await Usable(userId).AsNoTracking().OrderBy(t => t.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. tokens.Select((t, i) => new ApiTokenView(t, i >= (limits.ApiTokens ?? int.MaxValue)))];
    }

    public Task<CreatedApiToken> CreateAsync(Guid userId, NewApiToken request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > ApiToken.NameMaxLength)
        {
            throw Validation.Failed("name", $"Use 1 to {ApiToken.NameMaxLength} characters.");
        }

        var scopes = (request.Scopes ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (scopes.Count == 0 || scopes.Any(s => !ApiScopes.All.Contains(s)))
        {
            throw Validation.Failed("scopes", $"Use at least one of {string.Join(", ", ApiScopes.All)}.");
        }

        if (request.ExpiresInDays is < 1 or > ApiToken.MaxExpiryDays)
        {
            throw Validation.Failed("expiresInDays", $"Tokens expire after 1 to {ApiToken.MaxExpiryDays} days, or never.");
        }

        return db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(userId, ct).ConfigureAwait(false); // count, then insert
            var plan = await entitlements.GetAsync(userId, ct).ConfigureAwait(false);
            if (plan.Limits.ReadOnlyApiTokens && !scopes.All(ApiScopes.IsReadOnly))
            {
                throw new AppException(ErrorCodes.FeatureNotInPlan, "Your plan allows API tokens with read scopes only.");
            }

            var used = await Usable(userId).CountAsync(ct).ConfigureAwait(false);
            if (PlanLimits.CheckAdd(PlanLimit.ApiTokens, plan.Limits.ApiTokens, used) is { } exceeded)
            {
                throw EntitlementErrors.LimitReached(plan, exceeded);
            }

            var secret = ApiToken.TokenStart + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            var now = clock.Now();
            var token = new ApiToken
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                Name = name,
                Prefix = secret[..ApiToken.PrefixLength],
                TokenHash = Hash(secret),
                Scopes = scopes,
                CreatedAt = now,
                ExpiresAt = request.ExpiresInDays is { } days ? now + Duration.FromDays(days) : null,
            };
            db.ApiTokens.Add(token);
            audit.Record(AccountAuditActions.ApiTokenCreated, AccountAuditActions.ResourceType, userId.ToString(), null, State(token), userId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new CreatedApiToken(token, secret);
        }, cancellationToken);
    }

    /// <summary>Revokes one of the user's tokens (idempotent); others are not found.</summary>
    public async Task RevokeAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken = default)
    {
        var token = await db.ApiTokens.SingleOrDefaultAsync(t => t.Id == tokenId && t.UserId == userId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "API token not found.");
        if (token.RevokedAt is null)
        {
            Revoke(token);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Stages the revocation of all tokens of a user (password reset, "sign out everywhere"); the caller saves.</summary>
    public async Task RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        foreach (var token in await Usable(userId).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            Revoke(token);
        }
    }

    /// <summary>
    /// Resolves a presented token: null when it is unknown, revoked or its account is being deleted (cancelling the
    /// deletion makes it work again). An expired token throws
    /// <c>401 token_expired</c>, one over the plan's limit <c>402 plan_limit_reached</c>,
    /// one of a suspended account <c>403 account_suspended</c>.
    /// </summary>
    public async Task<ApiTokenIdentity?> AuthenticateAsync(string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.Length != ApiToken.TokenLength || !secret.StartsWith(ApiToken.TokenStart, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = Hash(secret);
        var token = await db.ApiTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash && t.RevokedAt == null, cancellationToken).ConfigureAwait(false);
        if (token is null || await users.FeedOwnerAsync(token.UserId, cancellationToken).ConfigureAwait(false) is not { Deleted: false })
        {
            return null;
        }

        var now = clock.Now();
        if (token.ExpiresAt is { } expiry && expiry <= now)
        {
            throw new AppException(ErrorCodes.TokenExpired, "This API token has expired. Create a new one.");
        }

        if (await users.AnySuspendedAsync([token.UserId], cancellationToken).ConfigureAwait(false))
        {
            throw new AppException(ErrorCodes.AccountSuspended, "This account is suspended. Contact support.");
        }

        var plan = await entitlements.GetAsync(token.UserId, cancellationToken).ConfigureAwait(false);
        if (plan.Limits.ApiTokens is { } max)
        {
            var older = await Usable(token.UserId).CountAsync(t => t.Id < token.Id, cancellationToken).ConfigureAwait(false);
            if (older >= max)
            {
                throw EntitlementErrors.LimitReached(plan, new PlanLimitExceeded(PlanLimit.ApiTokens, max, older + 1));
            }
        }

        if (token.LastUsedAt is not { } last || now - last >= _lastUsedPrecision)
        {
            await db.ApiTokens.Where(t => t.Id == token.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string> scopes = plan.Limits.ReadOnlyApiTokens ? [.. token.Scopes.Where(ApiScopes.IsReadOnly)] : [.. token.Scopes];
        return new ApiTokenIdentity(token.Id, token.UserId, plan.Plan, scopes);
    }

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    /// <summary>What the audit log keeps: never the token or its hash.</summary>
    private static object State(ApiToken token) => new { token.Id, token.Name, token.Prefix, token.Scopes, ExpiresAt = token.ExpiresAt?.ToDateTimeOffset() };

    private IQueryable<ApiToken> Usable(Guid userId)
    {
        var now = clock.Now();
        return db.ApiTokens.Where(t => t.UserId == userId && t.RevokedAt == null && (t.ExpiresAt == null || t.ExpiresAt > now));
    }

    private void Revoke(ApiToken token)
    {
        token.RevokedAt = clock.Now();
        audit.Record(AccountAuditActions.ApiTokenRevoked, AccountAuditActions.ResourceType, token.UserId.ToString(), State(token), new { RevokedAt = token.RevokedAt.Value.ToDateTimeOffset() }, token.UserId);
    }
}
