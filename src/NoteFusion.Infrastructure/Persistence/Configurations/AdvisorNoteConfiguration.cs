using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class AdvisorNoteConfiguration : IEntityTypeConfiguration<AdvisorNote>
{
    public void Configure(EntityTypeBuilder<AdvisorNote> builder)
    {
        builder.ToTable("advisor_notes");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Json).IsRequired();
        builder.HasIndex(n => new { n.Kind, n.CreatedAtUtc });
        builder.HasIndex(n => new { n.UserId, n.Kind, n.CreatedAtUtc });
        // A reading or follow-up goes with its account; the admin who wrote it may leave without taking it.
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
