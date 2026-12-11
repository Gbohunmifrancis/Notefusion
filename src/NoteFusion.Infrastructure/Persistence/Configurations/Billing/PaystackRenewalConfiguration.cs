using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;

namespace NoteFusion.Infrastructure.Persistence.Configurations.Billing;

/// <summary>
/// Maps <see cref="PaystackRenewal"/>: one row an account and kind (Pro or choir), so a member is never charged twice for
/// one period; the renewing index serves the hourly sweep. Gone with the account, card authorization and all.
/// </summary>
public sealed class PaystackRenewalConfiguration : IEntityTypeConfiguration<PaystackRenewal>
{
    public void Configure(EntityTypeBuilder<PaystackRenewal> builder)
    {
        builder.ToTable("paystack_renewals");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.AuthorizationCode).HasMaxLength(PaystackRenewal.CodeMaxLength).IsRequired();
        builder.Property(r => r.Email).HasMaxLength(PaystackRenewal.EmailMaxLength).IsRequired();
        builder.Property(r => r.Card).HasMaxLength(PaystackRenewal.CardMaxLength);
        builder.Property(r => r.StoppedReason).HasMaxLength(PaystackRenewal.ReasonMaxLength);
        builder.Property(r => r.PendingReference).HasMaxLength(PaystackRenewal.ReferenceMaxLength);
        builder.Ignore(r => r.HasPaymentIssue);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => new { r.UserId, r.Choir }).IsUnique();
        builder.HasIndex(r => r.Renews);
    }
}
