using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;

namespace NoteFusion.Infrastructure.Persistence.Configurations.Billing;

/// <summary>
/// Maps <see cref="BachsSubscription"/>. Bachs' subscription id is unique, which keeps one subscription on one
/// account; the account index serves the membership's "renews on" read and stopping auto-renew. Gone with the account.
/// </summary>
public sealed class BachsSubscriptionConfiguration : IEntityTypeConfiguration<BachsSubscription>
{
    public void Configure(EntityTypeBuilder<BachsSubscription> builder)
    {
        builder.ToTable("bachs_subscriptions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        builder.Property(s => s.SubscriptionId).HasMaxLength(BachsSubscription.IdMaxLength).IsRequired();
        builder.Property(s => s.CustomerId).HasMaxLength(BachsSubscription.IdMaxLength);
        builder.Property(s => s.CheckoutReference).HasMaxLength(100);
        builder.Property(s => s.Status).HasMaxLength(BachsSubscription.StatusMaxLength).IsRequired();
        builder.Property(s => s.CreatedAtUtc).IsRequired();
        builder.Property(s => s.UpdatedAtUtc).IsRequired();

        builder.Ignore(s => s.Renews);
        builder.Ignore(s => s.HasPaymentIssue);
        builder.Ignore(s => s.IsOpen);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(s => s.SubscriptionId).IsUnique();
        builder.HasIndex(s => s.UserId);
    }
}
