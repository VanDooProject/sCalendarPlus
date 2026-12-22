using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalenderPlus.Core.Notifications;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Infrastructure.Notifications;

/// <summary><c>notifications</c> (docs/architecture/data-model.md §6).</summary>
internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Type).HasMaxLength(50);
        builder.Property(n => n.Title).HasMaxLength(Notification.TitleMaxLength);
        builder.Property(n => n.Text).HasMaxLength(Notification.TextMaxLength);
        builder.Property(n => n.Link).HasMaxLength(Notification.LinkMaxLength);

        builder.HasIndex(n => new { n.UserId, n.Id });
        builder.HasIndex(n => n.CreatedAt); // retention

        builder.HasOne<AppUser>().WithMany().HasForeignKey(n => n.UserId)
            .HasConstraintName("fk_notifications_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary><c>notification_preferences</c>: at most one row per user.</summary>
internal sealed class NotificationPreferencesConfiguration : IEntityTypeConfiguration<NotificationPreferences>
{
    public void Configure(EntityTypeBuilder<NotificationPreferences> builder)
    {
        builder.ToTable("notification_preferences");
        builder.HasKey(p => p.UserId);
        builder.Property(p => p.UserId).ValueGeneratedNever();

        builder.HasIndex(p => p.DigestNextAt).HasFilter("digest_next_at IS NOT NULL");

        builder.HasOne<AppUser>().WithOne().HasForeignKey<NotificationPreferences>(p => p.UserId)
            .HasConstraintName("fk_notification_preferences_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
