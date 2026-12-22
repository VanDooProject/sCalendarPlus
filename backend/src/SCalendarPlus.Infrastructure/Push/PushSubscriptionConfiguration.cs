using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Notifications;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Push;

/// <summary><c>push_subscriptions</c> (docs/architecture/data-model.md §2).</summary>
internal sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        builder.ToTable("push_subscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Endpoint).HasMaxLength(PushSubscription.EndpointMaxLength);

        builder.HasIndex(s => s.Endpoint).IsUnique();
        builder.HasIndex(s => s.UserId);

        builder.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId)
            .HasConstraintName("fk_push_subscriptions_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
