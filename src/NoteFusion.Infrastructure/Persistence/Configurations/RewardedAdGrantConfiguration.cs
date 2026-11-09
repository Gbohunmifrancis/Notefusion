using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class RewardedAdGrantConfiguration : IEntityTypeConfiguration<RewardedAdGrant>
{
    public void Configure(EntityTypeBuilder<RewardedAdGrant> builder)
    {
        builder.ToTable("rewarded_ad_grants");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.TransactionId).HasMaxLength(RewardedAdGrant.TransactionIdMaxLength).IsRequired();
        builder.Property(g => g.Target).HasMaxLength(RewardedAdGrant.TargetMaxLength).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(g => g.TransactionId).IsUnique();
        builder.HasIndex(g => new { g.UserId, g.CreatedAtUtc });
    }
}
