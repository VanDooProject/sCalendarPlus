using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NodaTime;
using SCalenderPlus.Application.Common;
using SCalenderPlus.Application.Erasures;
using SCalenderPlus.Infrastructure.Persistence;

namespace SCalenderPlus.Infrastructure.Erasures;

/// <summary>A final deletion (<c>erasures</c>): ids only. Table and column names are also used by <c>restore.sh</c>.</summary>
internal sealed class Erasure
{
    /// <summary>One of <see cref="ErasureKinds"/>.</summary>
    public required string Kind { get; set; }

    public Guid SubjectId { get; set; }

    public Instant ErasedAt { get; set; }
}

internal sealed class ErasureConfiguration : IEntityTypeConfiguration<Erasure>
{
    public void Configure(EntityTypeBuilder<Erasure> builder)
    {
        builder.ToTable("erasures");
        builder.HasKey(e => new { e.Kind, e.SubjectId });
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.HasIndex(e => e.ErasedAt);
    }
}

internal sealed class ErasureLog(AppDbContext db, IClock clock) : IErasureLog
{
    public Task RecordAsync(string kind, Guid subjectId, CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlAsync(
            $"INSERT INTO erasures (kind, subject_id, erased_at) VALUES ({kind}, {subjectId}, {clock.Now()}) ON CONFLICT DO NOTHING",
            cancellationToken);
}
