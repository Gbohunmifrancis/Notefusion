using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class TipPushConfiguration : IEntityTypeConfiguration<TipPush>
{
    public void Configure(EntityTypeBuilder<TipPush> builder)
    {
        builder.ToTable("tip_pushes");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Kind).HasMaxLength(20).IsRequired();
        builder.Property(p => p.Key).HasMaxLength(TipPush.KeyMaxLength).IsRequired();
        builder.Property(p => p.Error).HasMaxLength(TipPush.ErrorMaxLength);
        // A tip about one thing is pushed once: the claim.
        builder.HasIndex(p => new { p.UserId, p.Key }).IsUnique();
        // The limits read an account's recent rows.
        builder.HasIndex(p => new { p.UserId, p.CreatedAtUtc });
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
