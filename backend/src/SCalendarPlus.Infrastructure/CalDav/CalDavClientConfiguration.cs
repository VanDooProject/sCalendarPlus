using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.CalDav;
using SCalendarPlus.Core.Calendars;
using SCalendarPlus.Core.Events;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.CalDav;

/// <summary><c>caldav_connections</c> (docs/architecture/data-model.md §5).</summary>
internal sealed class CalDavConnectionConfiguration : IEntityTypeConfiguration<CalDavConnection>
{
    public void Configure(EntityTypeBuilder<CalDavConnection> builder)
    {
        builder.ToTable("caldav_connections");
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Name).HasMaxLength(CalDavConnection.NameMaxLength);
        builder.Property(c => c.ServerUrl).HasMaxLength(CalDavConnection.UrlMaxLength);
        builder.Property(c => c.Username).HasMaxLength(CalDavConnection.UsernameMaxLength);
        builder.Property(c => c.ProtectedPassword).HasMaxLength(CalDavConnection.ProtectedPasswordMaxLength);
        builder.HasIndex(c => c.UserId);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_caldav_connections_users_user_id");
    }
}

/// <summary><c>caldav_links</c>.</summary>
internal sealed class CalDavLinkConfiguration : IEntityTypeConfiguration<CalDavLink>
{
    public void Configure(EntityTypeBuilder<CalDavLink> builder)
    {
        builder.ToTable("caldav_links", t =>
        {
            t.HasCheckConstraint("ck_caldav_links_mode", "mode BETWEEN 0 AND 2");

            // A live-only link never has a local copy (data protection of booking guests relies on it).
            t.HasCheckConstraint("ck_caldav_links_live_only", "(mode = 2) = (calendar_id IS NULL)");
        });
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Url).HasMaxLength(CalDavConnection.UrlMaxLength);
        builder.Property(l => l.Name).HasMaxLength(CalDavLink.NameMaxLength);
        builder.Property(l => l.CTag).HasMaxLength(CalDavLink.CTagMaxLength);
        builder.Property(l => l.LastError).HasMaxLength(CalDavLink.ErrorMaxLength);
        builder.Property(l => l.Version).IsRowVersion();
        builder.HasIndex(l => new { l.ConnectionId, l.Url }).IsUnique();
        builder.HasIndex(l => l.CalendarId).IsUnique(); // one link per local calendar
        builder.HasIndex(l => l.NextRunAt).HasFilter("mode <> 2"); // the worker's search for due links
        builder.HasOne(l => l.Connection).WithMany(c => c.Links).HasForeignKey(l => l.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Calendar>().WithMany().HasForeignKey(l => l.CalendarId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary><c>caldav_linked_events</c>.</summary>
internal sealed class CalDavLinkedEventConfiguration : IEntityTypeConfiguration<CalDavLinkedEvent>
{
    public void Configure(EntityTypeBuilder<CalDavLinkedEvent> builder)
    {
        builder.ToTable("caldav_linked_events");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Href).HasMaxLength(CalDavLinkedEvent.HrefMaxLength);
        builder.Property(e => e.ETag).HasMaxLength(CalDavLinkedEvent.ETagMaxLength);
        builder.Property(e => e.Skipped).HasMaxLength(CalDavLinkedEvent.ReasonMaxLength);
        builder.HasIndex(e => new { e.LinkId, e.Href }).IsUnique();
        builder.HasIndex(e => new { e.LinkId, e.EventId }).IsUnique();
        builder.HasIndex(e => e.EventId);
        builder.HasOne<CalDavLink>().WithMany().HasForeignKey(e => e.LinkId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Event>().WithMany().HasForeignKey(e => e.EventId).OnDelete(DeleteBehavior.SetNull);
    }
}
