using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SCalendarPlus.Core.Billing;

namespace SCalendarPlus.Infrastructure.Billing;

/// <summary><c>billing_customers</c>, <c>subscriptions</c>, <c>plan_grants</c> and <c>billing_events</c> (docs/architecture/data-model.md §7).</summary>
internal sealed class BillingConfiguration :
    IEntityTypeConfiguration<BillingCustomer>, IEntityTypeConfiguration<Subscription>, IEntityTypeConfiguration<PlanGrant>, IEntityTypeConfiguration<ProcessedBillingEvent>
{
    private const int ProviderIdMaxLength = 255;

    public void Configure(EntityTypeBuilder<BillingCustomer> builder)
    {
        builder.ToTable("billing_customers");
        builder.HasKey(c => new { c.SubjectType, c.SubjectId });
        builder.Property(c => c.SubjectType).HasConversion<short>();
        builder.Property(c => c.ProviderCustomerId).HasMaxLength(ProviderIdMaxLength);
        builder.HasIndex(c => c.ProviderCustomerId).IsUnique();
    }

    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        // No FK on the subject (user or organization): invoices outlive accounts, and so does their subscription record.
        builder.ToTable("subscriptions");
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.SubjectType).HasConversion<short>();
        builder.Property(s => s.ProviderSubscriptionId).HasMaxLength(ProviderIdMaxLength);
        builder.Property(s => s.Plan).HasConversion<short>();
        builder.Property(s => s.AddOn).HasConversion<short?>();
        builder.Property(s => s.Interval).HasConversion<short>();
        builder.Property(s => s.Status).HasConversion<short>();
        builder.HasIndex(s => s.ProviderSubscriptionId).IsUnique();
        builder.HasIndex(s => new { s.SubjectType, s.SubjectId });
    }

    public void Configure(EntityTypeBuilder<PlanGrant> builder)
    {
        // No FKs, like subscriptions: who was given what stays known.
        builder.ToTable("plan_grants");
        builder.Property(g => g.Id).ValueGeneratedNever();
        builder.Property(g => g.SubjectType).HasConversion<short>();
        builder.Property(g => g.Plan).HasConversion<short>();
        builder.Property(g => g.AddOn).HasConversion<short?>();
        builder.Property(g => g.Note).HasMaxLength(PlanGrant.MaxNoteLength);
        builder.Ignore(g => g.EntitledUntil);
        builder.HasIndex(g => new { g.SubjectType, g.SubjectId });
    }

    public void Configure(EntityTypeBuilder<ProcessedBillingEvent> builder)
    {
        builder.ToTable("billing_events");
        builder.Property(e => e.Id).HasMaxLength(ProviderIdMaxLength);
        builder.Property(e => e.Type).HasMaxLength(ProviderIdMaxLength);
    }
}
