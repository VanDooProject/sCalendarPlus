using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Reminders;

/// <summary><c>event_reminders</c> (docs/architecture/data-model.md §4).</summary>
internal sealed class EventReminderConfiguration : IEntityTypeConfiguration<EventReminder>
{
    public void Configure(EntityTypeBuilder<EventReminder> builder)
    {
        builder.ToTable("event_reminders");
        builder.HasKey(r => new { r.EventId, r.UserId, r.MinutesBefore });

        // Reminders go with the event (soft-deleted, then purged) and with the account.
        builder.HasOne<Event>().WithMany().HasForeignKey(r => r.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(r => r.UserId);
        builder.HasIndex(r => r.NextFireAt).HasFilter("next_fire_at IS NOT NULL");
    }
}
