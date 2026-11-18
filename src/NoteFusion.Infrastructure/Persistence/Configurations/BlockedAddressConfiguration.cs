using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="BlockedAddress"/>: an address (its hash) kept away from the admin routes and accounts.</summary>
public sealed class BlockedAddressConfiguration : IEntityTypeConfiguration<BlockedAddress>
{
    public void Configure(EntityTypeBuilder<BlockedAddress> builder)
    {
        builder.ToTable("blocked_addresses");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.AddressKey).HasMaxLength(AdminSignIn.KeyLength).IsRequired();
        builder.Property(b => b.Reason).HasMaxLength(BlockedAddress.ReasonMaxLength).IsRequired();
        builder.Property(b => b.TokenHash).HasMaxLength(64);
        builder.HasIndex(b => b.TokenHash).IsUnique();
        builder.HasIndex(b => new { b.AddressKey, b.UntilUtc });
    }
}
