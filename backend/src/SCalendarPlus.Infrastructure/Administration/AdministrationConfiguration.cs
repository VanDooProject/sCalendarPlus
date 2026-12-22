using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Administration;
using SCalendarPlus.Core.Bookings;
using SCalendarPlus.Core.Calendars;

namespace SCalendarPlus.Infrastructure.Administration;

/// <summary><c>abuse_reports</c> and <c>feature_flags</c> (data-model.md §8).</summary>
internal sealed class AdministrationConfiguration : IEntityTypeConfiguration<AbuseReport>, IEntityTypeConfiguration<FeatureFlag>
{
    public void Configure(EntityTypeBuilder<AbuseReport> builder)
    {
        builder.ToTable("abuse_reports", t => t.HasCheckConstraint("ck_abuse_reports_target", "num_nonnulls(share_link_id, booking_page_id) = 1"));
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Reason).HasConversion<short>();
        builder.Property(r => r.Resolution).HasConversion<short?>();
        builder.Property(r => r.Details).HasMaxLength(AbuseReport.DetailsMaxLength);
        builder.Property(r => r.ReporterEmail).HasMaxLength(AbuseReport.EmailMaxLength);
        builder.Property(r => r.Note).HasMaxLength(AbuseReport.NoteMaxLength);
        builder.HasIndex(r => r.ShareLinkId);
        builder.HasIndex(r => r.BookingPageId);
        builder.HasIndex(r => r.Id).HasFilter("resolved_at IS NULL").HasDatabaseName("ix_abuse_reports_open");

        // Reports go with their (hard-deleted) link or page: nothing is left to take down.
        builder.HasOne<ShareLink>().WithMany().HasForeignKey(r => r.ShareLinkId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<BookingPage>().WithMany().HasForeignKey(r => r.BookingPageId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<FeatureFlag> builder)
    {
        builder.ToTable("feature_flags");
        builder.HasKey(f => f.Key);
        builder.Property(f => f.Key).HasMaxLength(FeatureFlag.KeyMaxLength);
    }
}
