using System.Buffers.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Core.Notifications;

namespace SCalenderPlus.Application.Push;

/// <summary>The browsers that receive a user's notifications (api.md "Web push").</summary>
public sealed class PushSubscriptionService(IAppDbContext db, IOptions<WebPushOptions> options, IClock clock)
{
    /// <summary>The oldest ones make room.</summary>
    public const int MaxPerUser = 20;

    /// <summary>What browsers subscribe with; null when web push is off.</summary>
    public string? PublicKey => options.Value.Enabled ? options.Value.VapidPublicKey : null;

    /// <summary>Adds or refreshes a browser. One that belonged to another account moves: it has one signed-in user.</summary>
    /// <param name="p256dh">Base64url, as is <paramref name="auth"/>.</param>
    public async Task<Guid> SaveAsync(Guid userId, string endpoint, string p256dh, string auth, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
        {
            throw new AppException(ErrorCodes.Conflict, "Web push is not set up on this instance.");
        }

        if (endpoint is not { Length: > 0 and <= PushSubscription.EndpointMaxLength }
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps
            || url.UserInfo.Length > 0)
        {
            throw Validation.Failed("endpoint", "Must be an https URL.");
        }

        var key = Decode(p256dh);
        if (key is null || !WebPushCrypto.IsPublicKey(key))
        {
            throw Validation.Failed("p256dh", "Must be a P-256 public key.");
        }

        var secret = Decode(auth);
        if (secret is not { Length: WebPushCrypto.AuthLength })
        {
            throw Validation.Failed("auth", "Must be 16 bytes.");
        }

        var subscription = await db.PushSubscriptions.SingleOrDefaultAsync(s => s.Endpoint == url.AbsoluteUri, cancellationToken).ConfigureAwait(false);
        if (subscription is null)
        {
            subscription = new PushSubscription { Endpoint = url.AbsoluteUri, CreatedAt = clock.Now() };
            db.PushSubscriptions.Add(subscription);
            var surplus = await db.PushSubscriptions.Where(s => s.UserId == userId)
                .OrderByDescending(s => s.Id).Skip(MaxPerUser - 1)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            db.PushSubscriptions.RemoveRange(surplus);
        }

        subscription.UserId = userId;
        subscription.P256dh = key;
        subscription.Auth = secret;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // Another tab saved or removed the same browser meanwhile.
            throw new AppException(ErrorCodes.Conflict, "The subscription was changed at the same time. Try again.");
        }

        return subscription.Id;
    }

    /// <exception cref="AppException"><c>not_found</c>: gone already, or another account's.</exception>
    public async Task DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken = default)
    {
        if (await db.PushSubscriptions.Where(s => s.Id == id && s.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new AppException(ErrorCodes.NotFound, "Subscription not found.");
        }
    }

    private static byte[]? Decode(string? value)
    {
        try
        {
            return value is { Length: <= 200 } ? Base64Url.DecodeFromChars(value) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
