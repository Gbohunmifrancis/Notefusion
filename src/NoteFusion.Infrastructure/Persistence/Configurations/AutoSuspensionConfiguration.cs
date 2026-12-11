using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AutoSuspension"/>: one row per account and reason, deleted with the account.</summary>
public sealed class AutoSuspensionConfiguration : IEntityTypeConfiguration<AutoSuspension>
{
    public void Configure(EntityTypeBuilder<AutoSuspension> builder)
    {
        builder.ToTable("auto_suspensions");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Reason).HasMaxLength(AutoSuspension.ReasonMaxLength).IsRequired();
        builder.Property(a => a.Evidence).HasMaxLength(AutoSuspension.EvidenceMaxLength).IsRequired();
        builder.Property(a => a.SuspendedAtUtc).IsRequired();
        builder.HasIndex(a => new { a.UserId, a.Reason }).IsUnique();
        builder.HasIndex(a => a.SuspendedAtUtc);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        // The matched account may be erased first; the row keeps its words.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.OtherUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
