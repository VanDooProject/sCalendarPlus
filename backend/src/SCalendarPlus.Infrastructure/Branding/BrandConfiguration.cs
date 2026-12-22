using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Branding;
using SCalendarPlus.Core.Organizations;
using SCalendarPlus.Infrastructure.Identity;

namespace SCalendarPlus.Infrastructure.Branding;

/// <summary><c>brands</c> and <c>brand_logos</c> (docs/architecture/data-model.md).</summary>
internal sealed class BrandConfiguration : IEntityTypeConfiguration<Brand>, IEntityTypeConfiguration<BrandLogo>
{
    public void Configure(EntityTypeBuilder<Brand> builder)
    {
        builder.ToTable("brands", t => t.HasCheckConstraint("ck_brands_one_owner", "num_nonnulls(owner_user_id, organization_id) = 1"));
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.Name).HasMaxLength(Brand.NameMaxLength);
        builder.Property(b => b.Color).HasMaxLength(Brand.ColorLength);
        builder.Property(b => b.Theme).HasConversion<short>();
        builder.Property(b => b.ImprintUrl).HasMaxLength(Brand.UrlMaxLength);
        builder.Property(b => b.ReplyTo).HasMaxLength(Brand.EmailMaxLength);
        builder.Property(b => b.LogoHash).HasMaxLength(16);
        builder.Property(b => b.Version).IsRowVersion();
        builder.Ignore(b => b.SubjectId);
        builder.HasIndex(b => b.OwnerUserId);
        builder.HasIndex(b => b.OrganizationId);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(b => b.OwnerUserId)
            .HasConstraintName("fk_brands_users_owner_user_id").OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Organization>().WithMany().HasForeignKey(b => b.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<BrandLogo> builder)
    {
        builder.ToTable("brand_logos");
        builder.HasKey(l => l.BrandId);
        builder.Property(l => l.ContentType).HasMaxLength(50);
        builder.HasOne<Brand>().WithOne().HasForeignKey<BrandLogo>(l => l.BrandId).OnDelete(DeleteBehavior.Cascade);
    }
}
