using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AdminSignIn"/>: an admin sign-in, its device and network hashes, gone with its account.</summary>
public sealed class AdminSignInConfiguration : IEntityTypeConfiguration<AdminSignIn>
{
    public void Configure(EntityTypeBuilder<AdminSignIn> builder)
    {
        builder.ToTable("admin_sign_ins");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Method).HasMaxLength(AdminSignIn.MethodMaxLength).IsRequired();
        builder.Property(s => s.Client).HasMaxLength(20);
        builder.Property(s => s.Device).HasMaxLength(AdminSignIn.DeviceMaxLength).IsRequired();
        builder.Property(s => s.AddressKey).HasMaxLength(AdminSignIn.KeyLength);
        builder.Property(s => s.NetworkKey).HasMaxLength(AdminSignIn.KeyLength);
        builder.Property(s => s.Status).HasConversion<int>();
        builder.Property(s => s.TokenHash).HasMaxLength(64);
        builder.HasIndex(s => s.TokenHash).IsUnique();

        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.AtUtc });
        builder.HasIndex(s => s.Status);
    }
}
