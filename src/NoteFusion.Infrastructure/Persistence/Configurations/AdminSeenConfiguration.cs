using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AdminSeen"/>: one row per admin and page, gone with the admin's account.</summary>
public sealed class AdminSeenConfiguration : IEntityTypeConfiguration<AdminSeen>
{
    public void Configure(EntityTypeBuilder<AdminSeen> builder)
    {
        builder.ToTable("admin_seen");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Area).HasMaxLength(20).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.AdminId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.AdminId, s.Area }).IsUnique();
    }
}
