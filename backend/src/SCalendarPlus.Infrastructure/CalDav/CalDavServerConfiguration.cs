using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.CalDav;

/// <summary><c>app_passwords</c>, <c>caldav_resources</c> and <c>event_alarms</c> (data-model.md §5).</summary>
internal sealed class CalDavServerConfiguration : IEntityTypeConfiguration<AppPassword>, IEntityTypeConfiguration<CalDavResource>, IEntityTypeConfiguration<EventAlarms>
{
    public void Configure(EntityTypeBuilder<AppPassword> builder)
    {
        builder.ToTable("app_passwords");
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(AppPassword.NameMaxLength);
        builder.HasIndex(p => p.SecretHash).IsUnique();
        builder.HasIndex(p => p.UserId);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId)
            .HasConstraintName("fk_app_passwords_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<CalDavResource> builder)
    {
        builder.ToTable("caldav_resources");
        builder.HasKey(r => r.EventId);
        builder.Property(r => r.EventId).ValueGeneratedNever();
        builder.Property(r => r.Name).HasMaxLength(CalDavResource.NameMaxLength);
        builder.HasIndex(r => new { r.CalendarId, r.Name }).IsUnique();
        builder.HasOne<Event>().WithMany().HasForeignKey(r => r.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Calendar>().WithMany().HasForeignKey(r => r.CalendarId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<EventAlarms> builder)
    {
        builder.ToTable("event_alarms");
        builder.HasKey(a => new { a.EventId, a.UserId });
        builder.Property(a => a.Alarms).HasMaxLength(EventAlarms.MaxLength);
        builder.HasIndex(a => a.UserId);
        builder.HasOne<Event>().WithMany().HasForeignKey(a => a.EventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId)
            .HasConstraintName("fk_event_alarms_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
