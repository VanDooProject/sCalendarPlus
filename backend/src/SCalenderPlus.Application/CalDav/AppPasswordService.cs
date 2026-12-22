using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Application.Auditing;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Errors;
using SCalenderPlus.Application.Persistence;
using SCalenderPlus.Application.Users;
using SCalenderPlus.Core.CalDav;

namespace SCalenderPlus.Application.CalDav;

/// <summary>A new app password with its secret — returned only here, never again.</summary>
public sealed record IssuedAppPassword(AppPassword Password, string Secret);

/// <summary>
/// App passwords for CalDAV clients (ical-caldav.md §3.1): every user manages only their own. The secret is 24
/// lower-case base32 characters in groups of four (120 random bits, easy to type on a phone); spaces, dashes and
/// case are ignored on sign-in.
/// </summary>
public sealed class AppPasswordService(IAppDbContext db, IUserDirectory users, IAuditLog audit, IClock clock)
{
    /// <summary>Active app passwords per user.</summary>
    public const int MaxPerUser = 25;

    public const string AuditResourceType = "app_password";

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private const int SecretLength = 24;

    private static readonly Duration _lastUsedResolution = Duration.FromMinutes(15);

    /// <summary>The caller's active app passwords, by creation.</summary>
    public async Task<IReadOnlyList<AppPassword>> ListAsync(Guid actorId, CancellationToken cancellationToken = default) =>
        await db.AppPasswords.AsNoTracking().Where(p => p.UserId == actorId && p.RevokedAt == null).OrderBy(p => p.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <exception cref="AppException"><c>validation_failed</c> (name), <c>conflict</c> beyond <see cref="MaxPerUser"/>.</exception>
    public async Task<IssuedAppPassword> CreateAsync(Guid actorId, string? name, CancellationToken cancellationToken = default)
    {
        var label = name?.Trim() ?? string.Empty;
        if (label.Length is 0 or > AppPassword.NameMaxLength)
        {
            throw Validation.Failed("name", $"Name the device or app (1 to {AppPassword.NameMaxLength} characters).");
        }

        return await db.InTransactionAsync(async ct =>
        {
            await db.LockAsync(actorId, ct).ConfigureAwait(false);
            if (await db.AppPasswords.CountAsync(p => p.UserId == actorId && p.RevokedAt == null, ct).ConfigureAwait(false) >= MaxPerUser)
            {
                throw new AppException(ErrorCodes.Conflict, $"You have {MaxPerUser} app passwords; revoke one you no longer use first.");
            }

            var secret = Generate();
            var password = new AppPassword
            {
                Id = Guid.CreateVersion7(),
                UserId = actorId,
                Name = label,
                SecretHash = Hash(secret),
                CreatedAt = clock.Now(),
            };
            db.AppPasswords.Add(password);
            audit.Record("app_password.created", AuditResourceType, password.Id.ToString(), null, new { password.Name }, actorId);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new IssuedAppPassword(password, secret);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revokes one of the caller's app passwords: the next request with it is refused.</summary>
    public async Task RevokeAsync(Guid actorId, Guid id, CancellationToken cancellationToken = default)
    {
        var password = await db.AppPasswords.SingleOrDefaultAsync(p => p.Id == id && p.UserId == actorId && p.RevokedAt == null, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException(ErrorCodes.NotFound, "App password not found.");
        Revoke(password);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes all of a user's app passwords, staged (the caller saves): a password reset means the account may have
    /// been in other hands, and app passwords outlive sessions.
    /// </summary>
    public async Task RevokeAllAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        foreach (var password in await db.AppPasswords.Where(p => p.UserId == userId && p.RevokedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            Revoke(password);
        }
    }

    /// <summary>
    /// The user signing in with <paramref name="email"/> and an active app password of theirs; null when anything is
    /// wrong (indistinguishable), also while the account is being deleted or suspended.
    /// </summary>
    public async Task<Guid?> AuthenticateAsync(string email, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(secret);
        if (Normalize(secret).Length != SecretLength)
        {
            return null;
        }

        var hash = Hash(secret);
        var password = await db.AppPasswords.AsNoTracking().SingleOrDefaultAsync(p => p.SecretHash == hash && p.RevokedAt == null, cancellationToken).ConfigureAwait(false);
        if (password is null
            || await users.FindByEmailAsync(email, cancellationToken).ConfigureAwait(false) is not { } user
            || user.Id != password.UserId
            || await users.FeedOwnerAsync(user.Id, cancellationToken).ConfigureAwait(false) is not { Deleted: false, Suspended: false })
        {
            return null;
        }

        var now = clock.Now();
        if (password.LastUsedAt is not { } last || now - last >= _lastUsedResolution)
        {
            await db.AppPasswords.Where(p => p.Id == password.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        }

        return user.Id;
    }

    private void Revoke(AppPassword password)
    {
        password.RevokedAt = clock.Now();
        audit.Record("app_password.revoked", AuditResourceType, password.Id.ToString(), new { password.Name }, null, password.UserId);
    }

    private static string Generate() =>
        string.Join('-', RandomNumberGenerator.GetString(Alphabet, SecretLength).Chunk(4).Select(c => new string(c)));

    private static string Normalize(string secret) => new([.. secret.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(secret)));
}
