using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Telegram;

/// <summary><c>telegram_links</c> (docs/architecture/data-model.md §2): at most one row per user.</summary>
internal sealed class TelegramLinkConfiguration : IEntityTypeConfiguration<TelegramLink>
{
    public void Configure(EntityTypeBuilder<TelegramLink> builder)
    {
        builder.ToTable("telegram_links");
        builder.HasKey(l => l.UserId);
        builder.Property(l => l.UserId).ValueGeneratedNever();
        builder.Property(l => l.ChatName).HasMaxLength(TelegramLink.ChatNameMaxLength);

        builder.HasIndex(l => l.CodeHash).IsUnique();
        builder.HasIndex(l => l.ChatId); // /stop; not unique: several users may link the same group

        builder.HasOne<AppUser>().WithOne().HasForeignKey<TelegramLink>(l => l.UserId)
            .HasConstraintName("fk_telegram_links_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
