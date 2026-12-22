using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Calendars;

/// <summary><c>user_event_filters</c> (docs/architecture/data-model.md §3): at most one row per user.</summary>
internal sealed class EventFilterConfiguration : IEntityTypeConfiguration<EventFilter>
{
    public void Configure(EntityTypeBuilder<EventFilter> builder)
    {
        builder.ToTable("user_event_filters");
        builder.HasKey(f => f.UserId);
        builder.Property(f => f.UserId).ValueGeneratedNever();
        builder.Property(f => f.Categories).HasColumnType("text[]");
        builder.HasOne<AppUser>().WithOne().HasForeignKey<EventFilter>(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
