using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Calendars;

/// <summary><c>event_attendees</c> (docs/architecture/data-model.md §4): one row per event and invited user.</summary>
internal sealed class EventAttendeeConfiguration : IEntityTypeConfiguration<EventAttendee>
{
    public void Configure(EntityTypeBuilder<EventAttendee> builder)
    {
        builder.ToTable("event_attendees");
        builder.HasKey(a => new { a.EventId, a.UserId });
        builder.Property(a => a.Status).HasConversion<short>();

        // Invitations go with the event (soft-deleted, then purged) and with the account.
        builder.HasOne<Event>().WithMany().HasForeignKey(a => a.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => a.UserId);
    }
}
