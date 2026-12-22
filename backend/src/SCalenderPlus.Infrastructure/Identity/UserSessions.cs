using System.Net;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Identity;

/// <summary>
/// The sign-ins of users (<see cref="UserSession"/>). Every method writes on its own (no pending change is left in
/// the unit of work); inside a transaction they take part in it.
/// </summary>
public sealed class UserSessions(AppDbContext db, IClock clock)
{
    /// <summary>A session ends after this time without a request (same as the cookie's sliding expiry).</summary>
    public static readonly Duration Lifetime = Duration.FromDays(14);

    /// <summary>How stale <see cref="UserSession.LastSeenAt"/> may get, so that not every request writes.</summary>
    public static readonly Duration TouchInterval = Duration.FromMinutes(5);

    /// <summary>Starts a session and drops the user's expired ones.</summary>
    public async Task<Guid> StartAsync(Guid userId, IPAddress? ip, string? userAgent, CancellationToken cancellationToken = default)
    {
        var now = clock.GetCurrentInstant();
        await db.UserSessions.Where(s => s.UserId == userId && s.LastSeenAt <= now - Lifetime)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        var session = new UserSession
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            CreatedAt = now,
            LastSeenAt = now,
            Ip = ip,
            UserAgent = Truncate(userAgent),
        };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return session.Id;
    }

    /// <summary>Whether the session is still valid; records the request when the last record is old enough.</summary>
    public async Task<bool> ValidateAsync(Guid id, Guid userId, IPAddress? ip, string? userAgent, CancellationToken cancellationToken = default)
    {
        var now = clock.GetCurrentInstant();
        var lastSeen = await db.UserSessions.AsNoTracking()
            .Where(s => s.Id == id && s.UserId == userId)
            .Select(s => (Instant?)s.LastSeenAt)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (lastSeen is null || lastSeen <= now - Lifetime)
        {
            return false;
        }

        if (lastSeen > now - TouchInterval)
        {
            return true;
        }

        // Zero rows: revoked since the query above.
        var agent = Truncate(userAgent);
        return await db.UserSessions.Where(s => s.Id == id)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.Ip, ip).SetProperty(x => x.UserAgent, agent),
                cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>Whether the session began less than <paramref name="age"/> ago.</summary>
    public Task<bool> StartedWithinAsync(Guid id, Duration age, CancellationToken cancellationToken = default)
    {
        var earliest = clock.GetCurrentInstant() - age;
        return db.UserSessions.AnyAsync(s => s.Id == id && s.CreatedAt > earliest, cancellationToken);
    }

    /// <summary>The user's active sessions, most recently used first.</summary>
    public async Task<IReadOnlyList<UserSession>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var oldest = clock.GetCurrentInstant() - Lifetime;
        return await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.LastSeenAt > oldest)
            .OrderByDescending(s => s.LastSeenAt).ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends one session of the user; false when there is none with this id.</summary>
    public async Task<bool> EndAsync(Guid id, Guid userId, CancellationToken cancellationToken = default) =>
        await db.UserSessions.Where(s => s.Id == id && s.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) > 0;

    /// <summary>Ends all sessions of the user except <paramref name="keep"/>; returns how many.</summary>
    public Task<int> EndAllAsync(Guid userId, Guid? keep = null, CancellationToken cancellationToken = default) =>
        db.UserSessions.Where(s => s.UserId == userId && s.Id != keep).ExecuteDeleteAsync(cancellationToken);

    private static string? Truncate(string? userAgent) =>
        userAgent is { Length: > UserSession.UserAgentMaxLength } ? userAgent[..UserSession.UserAgentMaxLength] : userAgent;
}
