using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalenderPlus.Core.Calendars;
using SCalenderPlus.Core.WebImport;

namespace SCalenderPlus.Infrastructure.WebImport;

/// <summary>The <c>web_import_*</c> tables (docs/architecture/data-model.md). They go with their calendar.</summary>
internal sealed class WebImportConfiguration :
    IEntityTypeConfiguration<WebImportSource>,
    IEntityTypeConfiguration<ImportApprover>,
    IEntityTypeConfiguration<ImportRun>,
    IEntityTypeConfiguration<ImportItem>,
    IEntityTypeConfiguration<ImportCandidate>
{
    private const int KeyMaxLength = 200;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public void Configure(EntityTypeBuilder<WebImportSource> builder)
    {
        builder.ToTable("web_import_sources", t => t.HasCheckConstraint("ck_web_import_sources_interval", "interval_hours >= 1"));
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Name).HasMaxLength(WebImportSource.NameMaxLength);
        builder.Property(s => s.Url).HasMaxLength(WebImportSource.UrlMaxLength);
        builder.Property(s => s.TimeZone).HasMaxLength(Calendar.TimeZoneMaxLength);
        builder.Property(s => s.Hints).HasMaxLength(WebImportSource.HintsMaxLength);
        builder.Property(s => s.Approval).HasConversion<short>();
        builder.Property(s => s.PausedReason).HasMaxLength(40);
        builder.Property(s => s.LastContentHash).HasMaxLength(64);
        builder.Property(s => s.HttpETag).HasColumnName("http_etag").HasMaxLength(WebImportSource.ETagMaxLength);
        builder.Property(s => s.Version).IsRowVersion();
        builder.Ignore(s => s.IsPaused);

        builder.HasIndex(s => s.CalendarId);
        builder.HasOne<Calendar>().WithMany().HasForeignKey(s => s.CalendarId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(s => s.Approvers).WithOne().HasForeignKey(a => a.SourceId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ImportApprover> builder)
    {
        builder.ToTable("web_import_approvers", t =>
            t.HasCheckConstraint("ck_web_import_approvers_principal", "(principal_type = 0 AND min_role IS NULL) OR (principal_type = 1 AND min_role IS NOT NULL)"));
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.PrincipalType).HasConversion<short>();
        builder.Property(a => a.MinRole).HasConversion<short?>();
        builder.Ignore(a => a.Principal);

        builder.HasIndex(a => new { a.SourceId, a.PrincipalType, a.PrincipalId }).IsUnique();

        // "What may I approve", and cleanup when a group goes.
        builder.HasIndex(a => new { a.PrincipalType, a.PrincipalId });
    }

    public void Configure(EntityTypeBuilder<ImportRun> builder)
    {
        builder.ToTable("web_import_runs");
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Status).HasConversion<short>();
        builder.Property(r => r.Path).HasConversion<short>();
        builder.Property(r => r.Error).HasMaxLength(ImportRun.ErrorMaxLength);
        builder.Property(r => r.Model).HasMaxLength(200);

        builder.HasIndex(r => new { r.SourceId, r.StartedAt });

        // The plan's monthly quota. Runs outlive their source, so deleting and adding one again does not reset it.
        builder.HasIndex(r => new { r.BillingOwnerId, r.StartedAt });
        builder.HasOne<WebImportSource>().WithMany().HasForeignKey(r => r.SourceId).OnDelete(DeleteBehavior.SetNull);
    }

    public void Configure(EntityTypeBuilder<ImportItem> builder)
    {
        builder.ToTable("web_import_items");
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.Key).HasMaxLength(KeyMaxLength);
        Content(builder.Property(i => i.Applied));
        builder.Property(i => i.Version).IsRowVersion();

        // No foreign key to events: the item is what keeps a deleted event from being imported again.
        builder.HasIndex(i => new { i.SourceId, i.Key }).IsUnique();
        builder.HasOne<WebImportSource>().WithMany().HasForeignKey(i => i.SourceId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<ImportCandidate> builder)
    {
        builder.ToTable("web_import_candidates");
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Key).HasMaxLength(KeyMaxLength);
        builder.Property(c => c.Action).HasConversion<short>();
        Content(builder.Property(c => c.Proposed));
        Content(builder.Property(c => c.Original));
        builder.Property(c => c.State).HasConversion<short>();
        builder.Property(c => c.Version).IsRowVersion();

        // At most one waiting change per entry; also the approval queue's index.
        builder.HasIndex(c => new { c.SourceId, c.Key }).IsUnique().HasFilter("state = 0");
        builder.HasIndex(c => new { c.SourceId, c.State, c.EndsAt });
        builder.HasOne<WebImportSource>().WithMany().HasForeignKey(c => c.SourceId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void Content(PropertyBuilder<ImportedEvent> property) =>
        property.HasColumnType("jsonb").HasConversion(
            e => JsonSerializer.Serialize(e, _json),
            json => JsonSerializer.Deserialize<ImportedEvent>(json, _json)!);
}
