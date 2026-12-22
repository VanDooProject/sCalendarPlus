using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Core.Permissions;
using SCalendarPlus.Core.Users;
using SCalendarPlus.Infrastructure.Auditing;
using SCalendarPlus.Infrastructure.Persistence;

namespace SCalendarPlus.Infrastructure.Identity;

/// <summary><c>data_exports</c> (data-model.md §5): one per user, gone with the account.</summary>
internal sealed class DataExportConfiguration : IEntityTypeConfiguration<DataExport>
{
    public void Configure(EntityTypeBuilder<DataExport> builder)
    {
        builder.ToTable("data_exports", t => t.HasCheckConstraint("ck_data_exports_ready", "(status = 1) = (content IS NOT NULL) AND (status = 1) = (expires_at IS NOT NULL)"));
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Status).HasConversion<short>();
        builder.HasIndex(e => e.UserId).IsUnique();
        builder.HasOne<AppUser>().WithOne().HasForeignKey<DataExport>(e => e.UserId)
            .HasConstraintName("fk_data_exports_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary><c>account</c>: profile and sign-in settings; never password hashes or two-factor secrets.</summary>
internal sealed class AccountExportSection(AppDbContext db) : IDataExportSection
{
    public string Name => "account";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var account = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.UserId, cancellationToken).ConfigureAwait(false);
        var logins = await db.UserLogins.AsNoTracking().Where(l => l.UserId == account.Id)
            .Select(l => new { Provider = l.LoginProvider, Email = l.ProviderDisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new
        {
            account.Id,
            account.Email,
            EmailVerified = account.EmailConfirmed,
            account.DisplayName,
            account.Locale,
            account.TimeZone,
            WeekStart = UserPreferences.FormatWeekStart(account.WeekStart),
            account.TimeFormat,
            account.TwoFactorEnabled,
            SignInProviders = logins,
            account.ConsentVersion,
            ConsentedAt = account.ConsentedAt?.ToDateTimeOffset(),
            CreatedAt = account.CreatedAt.ToDateTimeOffset(),
            UpdatedAt = account.UpdatedAt.ToDateTimeOffset(),
        };
    }
}

/// <summary>
/// <c>activity</c>: what the audit log holds about the user — their own actions, and what happened to their
/// account. Address and browser only of the user's own requests; the before/after snapshots are left out
/// because they can describe other people.
/// </summary>
internal sealed class ActivityExportSection(AppDbContext db) : IDataExportSection
{
    public string Name => "activity";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var id = user.UserId.ToString();
        var rows = await db.Set<AuditEvent>().AsNoTracking()
            .Where(e => e.ActorUserId == user.UserId || (e.ResourceType == AccountAuditActions.ResourceType && e.ResourceId == id))
            .OrderBy(e => e.At).ThenBy(e => e.Id)
            .Select(e => new { e.At, e.Action, e.ResourceType, e.ResourceId, e.ActorUserId, e.Ip, e.UserAgent })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(e =>
        {
            var mine = e.ActorUserId == user.UserId;
            return new
            {
                At = e.At.ToDateTimeOffset(),
                e.Action,
                e.ResourceType,
                e.ResourceId,
                Ip = mine ? e.Ip?.ToString() : null,
                UserAgent = mine ? e.UserAgent : null,
            };
        });
    }
}

/// <summary><c>sessions</c>: the browsers the user is signed in with; not their ids, which the cookies carry.</summary>
internal sealed class SessionsExportSection(UserSessions sessions) : IDataExportSection
{
    public string Name => "sessions";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken) =>
        (await sessions.ListAsync(user.UserId!.Value, cancellationToken).ConfigureAwait(false)).Select(s => new
        {
            CreatedAt = s.CreatedAt.ToDateTimeOffset(),
            LastSeenAt = s.LastSeenAt.ToDateTimeOffset(),
            s.UserAgent,
        });
}

/// <summary><c>passkeys</c>: what the user named them; not the credential ids and public keys.</summary>
internal sealed class PasskeysExportSection(AppDbContext db) : IDataExportSection
{
    public string Name => "passkeys";

    public async Task<object?> BuildAsync(PrincipalContext user, CancellationToken cancellationToken)
    {
        var rows = await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == user.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.OrderBy(p => p.Data.CreatedAt).Select(p => new { p.Data.Name, p.Data.CreatedAt, Synced = p.Data.IsBackedUp });
    }
}
