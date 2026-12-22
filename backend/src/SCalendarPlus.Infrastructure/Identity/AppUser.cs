using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NodaTime;
using SCalendarPlus.Application.Accounts;
using SCalendarPlus.Application.Administration;
using SCalendarPlus.Core.Users;

namespace SCalendarPlus.Infrastructure.Identity;

/// <summary>
/// An account (<c>users</c>, docs/architecture/data-model.md §2): ASP.NET Core Identity's user (email,
/// password hash, lockout, 2FA, security stamp) plus the product's profile columns. Identity types stay in
/// Infrastructure and the Api; the domain sees <see cref="Preferences"/> (Core) and the user id.
/// <see cref="IdentityUser{TKey}.UserName"/> always equals the email (login is by email).
/// </summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public const int DisplayNameMaxLength = 100;
    public const int EmailMaxLength = 256;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary><c>en</c> or <c>de</c> (<see cref="UserPreferences.SupportedLocales"/>).</summary>
    public string Locale { get; set; } = UserPreferences.DefaultLocale;

    /// <summary>IANA zone id, validated against tzdb.</summary>
    public string TimeZone { get; set; } = UserPreferences.DefaultTimeZone;

    /// <summary>First day of the week (<c>smallint</c>, 1 = Monday … 7 = Sunday).</summary>
    public IsoDayOfWeek WeekStart { get; set; } = IsoDayOfWeek.Monday;

    /// <summary><c>auto</c>, <c>12h</c> or <c>24h</c> (<see cref="UserPreferences.SupportedTimeFormats"/>).</summary>
    public string TimeFormat { get; set; } = UserPreferences.DefaultTimeFormat;

    /// <summary>Bumped on membership/role changes and overrides naming the user (permission caches, M1-C/M2).</summary>
    public long AclVersion { get; set; }

    public Instant CreatedAt { get; set; }

    public Instant UpdatedAt { get; set; }

    /// <summary>Set when the user requested deletion (14-day grace period, later milestone).</summary>
    public Instant? DeletedAt { get; set; }

    /// <summary>Version of the explicit consent text agreed to at sign-up (<c>SignUp:ConsentVersion</c>); null when none was asked.</summary>
    public string? ConsentVersion { get; set; }

    /// <summary>When that consent was given.</summary>
    public Instant? ConsentedAt { get; set; }

    /// <summary>Admin of the instance (admin console); set only by the command <c>admin grant</c>.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>Suspended by an admin: no sign-in, feeds and share links answer 404.</summary>
    public Instant? SuspendedAt { get; set; }

    public string? SuspensionReason { get; set; }

    /// <summary>When the trial-end reminder was sent (once per account); null = not yet.</summary>
    public Instant? TrialReminderSentAt { get; set; }

    public UserPreferences Preferences => new(Locale, TimeZone, WeekStart, TimeFormat);
}

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> builder)
    {
        builder.ToTable("users");
        builder.Property(u => u.Id).ValueGeneratedNever();
        builder.Property(u => u.DisplayName).HasMaxLength(AppUser.DisplayNameMaxLength);
        builder.Property(u => u.Locale).HasMaxLength(10);
        builder.Property(u => u.TimeZone).HasMaxLength(64);
        builder.Property(u => u.SuspensionReason).HasMaxLength(AdminService.ReasonMaxLength);
        builder.Property(u => u.WeekStart).HasConversion<short>();
        builder.Property(u => u.ConsentVersion).HasMaxLength(SignUpOptions.ConsentVersionMaxLength);

        // A database default, so that api replicas of the previous release can still insert users.
        builder.Property(u => u.TimeFormat).HasMaxLength(10).HasDefaultValue(UserPreferences.DefaultTimeFormat);

        // Identity's indexes, with conventional names; one account per email (data-model.md §2).
        builder.HasIndex(u => u.NormalizedEmail).IsUnique().HasDatabaseName("ix_users_normalized_email");
        builder.HasIndex(u => u.NormalizedUserName).IsUnique().HasDatabaseName("ix_users_normalized_user_name");
    }
}

internal sealed class IdentityTableConfiguration :
    IEntityTypeConfiguration<IdentityUserClaim<Guid>>,
    IEntityTypeConfiguration<IdentityUserLogin<Guid>>,
    IEntityTypeConfiguration<IdentityUserToken<Guid>>,
    IEntityTypeConfiguration<IdentityUserPasskey<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserClaim<Guid>> builder) => builder.ToTable("user_claims");

    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> builder) => builder.ToTable("user_logins");

    public void Configure(EntityTypeBuilder<IdentityUserToken<Guid>> builder) => builder.ToTable("user_tokens");

    /// <summary>
    /// The mapping of Identity's schema version 3, which <c>IdentityUserContext</c> applies only when the options are
    /// configured through dependency injection (not in the worker, the migrate command or <c>dotnet ef</c>).
    /// </summary>
    public void Configure(EntityTypeBuilder<IdentityUserPasskey<Guid>> builder)
    {
        builder.ToTable("user_passkeys");
        builder.HasKey(p => p.CredentialId);
        builder.Property(p => p.CredentialId).HasMaxLength(1024); // WebAuthn: at most 1023 bytes
        builder.OwnsOne(p => p.Data, data => data.ToJson("data"));
        builder.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId)
            .HasConstraintName("fk_user_passkeys_users_user_id").OnDelete(DeleteBehavior.Cascade).IsRequired();
    }
}
