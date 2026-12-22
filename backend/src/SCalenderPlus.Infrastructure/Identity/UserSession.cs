using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NodaTime;

namespace SCalenderPlus.Infrastructure.Identity;

/// <summary>
/// A signed-in browser (<c>user_sessions</c>, docs/architecture/api.md §3.3). The session cookie carries the id;
/// it is only valid while the row exists, so deleting the row signs that browser out with its next request.
/// </summary>
public sealed class UserSession
{
    public const int UserAgentMaxLength = 512;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public Instant CreatedAt { get; set; }

    /// <summary>Last request, updated at most every <see cref="UserSessions.TouchInterval"/>.</summary>
    public Instant LastSeenAt { get; set; }

    /// <summary>Address of the last recorded request (<c>inet</c>).</summary>
    public IPAddress? Ip { get; set; }

    public string? UserAgent { get; set; }
}

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions");
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Ip).HasColumnType("inet");
        builder.Property(s => s.UserAgent).HasMaxLength(UserSession.UserAgentMaxLength);
        builder.HasIndex(s => new { s.UserId, s.LastSeenAt });
        builder.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId)
            .HasConstraintName("fk_user_sessions_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
