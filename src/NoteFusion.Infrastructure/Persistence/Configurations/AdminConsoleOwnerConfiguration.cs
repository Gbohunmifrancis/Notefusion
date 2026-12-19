using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AdminConsoleOwner"/>: the one account that may use the admin routes, gone with its account.</summary>
public sealed class AdminConsoleOwnerConfiguration : IEntityTypeConfiguration<AdminConsoleOwner>
{
    public void Configure(EntityTypeBuilder<AdminConsoleOwner> builder)
    {
        builder.ToTable("admin_console_owner");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.SetAtUtc).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(o => o.UserId);
    }
}
