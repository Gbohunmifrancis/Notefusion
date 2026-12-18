using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AdminSession"/>: a signed-in admin session, where it came from, gone with its account.</summary>
public sealed class AdminSessionConfiguration : IEntityTypeConfiguration<AdminSession>
{
    public void Configure(EntityTypeBuilder<AdminSession> builder)
    {
        builder.ToTable("admin_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();   // the access token's sid, made before the row
        builder.Property(s => s.Method).HasMaxLength(AdminSession.MethodMaxLength).IsRequired();
        builder.Property(s => s.Client).HasMaxLength(8);
        builder.Property(s => s.Device).HasMaxLength(AdminSession.DeviceMaxLength).IsRequired();
        builder.Property(s => s.DeviceDetail).HasMaxLength(AdminSession.DeviceDetailMaxLength);
        builder.Property(s => s.IpAddress).HasMaxLength(AdminSession.IpMaxLength);
        builder.Property(s => s.AddressKey).HasMaxLength(AdminSession.KeyLength);
        builder.Property(s => s.City).HasMaxLength(AdminSession.PlaceMaxLength);
        builder.Property(s => s.Region).HasMaxLength(AdminSession.PlaceMaxLength);
        builder.Property(s => s.Country).HasMaxLength(AdminSession.PlaceMaxLength);
        builder.Property(s => s.Network).HasMaxLength(AdminSession.NetworkMaxLength);
        builder.Property(s => s.EndReason).HasMaxLength(AdminSession.EndReasonMaxLength);

        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.StartedAtUtc });
        builder.HasIndex(s => s.EndedAtUtc);
        builder.HasIndex(s => s.PlaceLookedUpAtUtc);
    }
}
