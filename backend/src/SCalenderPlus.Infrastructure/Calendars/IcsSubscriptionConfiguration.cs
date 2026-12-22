using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalenderPlus.Core.Calendars;

namespace SCalenderPlus.Infrastructure.Calendars;

/// <summary><c>ics_subscriptions</c> (docs/architecture/data-model.md §7).</summary>
internal sealed class IcsSubscriptionConfiguration : IEntityTypeConfiguration<IcsSubscription>
{
    public void Configure(EntityTypeBuilder<IcsSubscription> builder)
    {
        builder.ToTable("ics_subscriptions", t => t.HasCheckConstraint("ck_ics_subscriptions_interval_minutes", $"interval_minutes BETWEEN 1 AND {IcsSubscription.MaxIntervalMinutes}"));
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(IcsSubscription.NameMaxLength);
        builder.Property(s => s.Url).HasMaxLength(IcsSubscription.UrlMaxLength);
        builder.Property(s => s.LastError).HasMaxLength(IcsSubscription.ErrorMaxLength);
        builder.Property(s => s.HttpEtag).HasMaxLength(IcsSubscription.ValidatorMaxLength);
        builder.Property(s => s.HttpLastModified).HasMaxLength(IcsSubscription.ValidatorMaxLength);
        builder.Property(s => s.Version).IsRowVersion();
        builder.HasIndex(s => s.CalendarId);
        builder.HasIndex(s => s.NextRunAt).HasFilter("enabled"); // the worker's search for due subscriptions

        // Subscriptions go with their (hard-deleted) calendar.
        builder.HasOne<Calendar>().WithMany().HasForeignKey(s => s.CalendarId).OnDelete(DeleteBehavior.Cascade);
    }
}
