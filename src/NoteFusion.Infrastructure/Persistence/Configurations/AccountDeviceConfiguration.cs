using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AccountDevice"/>: an account's own devices, and every account on one device.</summary>
public sealed class AccountDeviceConfiguration : IEntityTypeConfiguration<AccountDevice>
{
    public void Configure(EntityTypeBuilder<AccountDevice> builder)
    {
        builder.ToTable("account_devices");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.DeviceHash).HasMaxLength(AccountDevice.DeviceHashMaxLength).IsRequired();
        builder.Property(d => d.FirstSeenAtUtc).IsRequired();
        builder.HasIndex(d => new { d.UserId, d.DeviceHash });
        builder.HasIndex(d => d.DeviceHash);
        builder.HasIndex(d => d.FirstSeenAtUtc);
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
