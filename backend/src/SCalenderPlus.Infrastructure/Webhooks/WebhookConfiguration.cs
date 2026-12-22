using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalenderPlus.Core.Webhooks;
using SCalenderPlus.Infrastructure.Identity;

namespace SCalenderPlus.Infrastructure.Webhooks;

/// <summary><c>webhooks</c> (docs/architecture/data-model.md §8).</summary>
internal sealed class WebhookConfiguration : IEntityTypeConfiguration<Webhook>
{
    public void Configure(EntityTypeBuilder<Webhook> builder)
    {
        builder.ToTable("webhooks");
        builder.Property(w => w.Id).ValueGeneratedNever();
        builder.Property(w => w.Name).HasMaxLength(Webhook.NameMaxLength);
        builder.Property(w => w.Url).HasMaxLength(Webhook.UrlMaxLength);
        builder.HasIndex(w => w.OwnerId);
        builder.HasIndex(w => w.CalendarIds).HasMethod("gin"); // checked with every change of an event or calendar
        builder.HasOne<AppUser>().WithMany().HasForeignKey(w => w.OwnerId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary><c>webhook_deliveries</c>.</summary>
internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("webhook_deliveries");
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Type).HasMaxLength(WebhookDelivery.TypeMaxLength);
        builder.Property(d => d.Status).HasConversion<short>();
        builder.Property(d => d.Error).HasMaxLength(WebhookDelivery.ErrorMaxLength);
        builder.HasIndex(d => new { d.WebhookId, d.CreatedAt });
        builder.HasIndex(d => new { d.WebhookId, d.EventId });
        builder.HasIndex(d => d.WebhookId).HasFilter("status = 0").HasDatabaseName("ix_webhook_deliveries_pending");
        builder.HasIndex(d => d.CreatedAt); // trimming
        builder.HasOne<Webhook>().WithMany().HasForeignKey(d => d.WebhookId).OnDelete(DeleteBehavior.Cascade);
    }
}
