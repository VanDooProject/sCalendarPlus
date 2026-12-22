using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalenderPlus.Core.Users;

namespace SCalenderPlus.Infrastructure.Identity;

/// <summary><c>api_tokens</c> (docs/architecture/data-model.md).</summary>
internal sealed class ApiTokenConfiguration : IEntityTypeConfiguration<ApiToken>
{
    public void Configure(EntityTypeBuilder<ApiToken> builder)
    {
        builder.ToTable("api_tokens");
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Name).HasMaxLength(ApiToken.NameMaxLength);
        builder.Property(t => t.Prefix).HasColumnName("token_prefix").HasMaxLength(ApiToken.PrefixLength);
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => t.UserId);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId)
            .HasConstraintName("fk_api_tokens_users_user_id").OnDelete(DeleteBehavior.Cascade);
    }
}
