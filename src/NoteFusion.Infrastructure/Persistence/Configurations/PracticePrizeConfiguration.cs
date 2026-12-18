using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class PracticePrizeConfiguration : IEntityTypeConfiguration<PracticePrize>
{
    public void Configure(EntityTypeBuilder<PracticePrize> builder)
    {
        builder.ToTable("practice_prizes");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Key).HasMaxLength(PracticePrize.KeyMaxLength).IsRequired();
        builder.HasIndex(p => new { p.UserId, p.Key }).IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
