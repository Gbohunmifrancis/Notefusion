using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="SharedDeviceFlag"/>: one row per pair of accounts, deleted with either.</summary>
public sealed class SharedDeviceFlagConfiguration : IEntityTypeConfiguration<SharedDeviceFlag>
{
    public void Configure(EntityTypeBuilder<SharedDeviceFlag> builder)
    {
        builder.ToTable("shared_device_flags");
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.DetectedAtUtc).IsRequired();
        builder.HasIndex(f => new { f.UserId, f.OtherUserId }).IsUnique();
        builder.HasIndex(f => f.OtherUserId);
        builder.HasIndex(f => f.NotifiedAtUtc);
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.OtherUserId).OnDelete(DeleteBehavior.Cascade);
    }
}
