using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="StudioProject"/>: the publishing studio's songs, newest first in the console.</summary>
public sealed class StudioProjectConfiguration : IEntityTypeConfiguration<StudioProject>
{
    public void Configure(EntityTypeBuilder<StudioProject> builder)
    {
        builder.ToTable("studio_projects");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Title).HasMaxLength(StudioProject.TitleMaxLength).IsRequired();
        builder.Property(p => p.Artist).HasMaxLength(StudioProject.ArtistMaxLength).IsRequired();
        builder.Property(p => p.Writers).HasMaxLength(StudioProject.WritersMaxLength).IsRequired();
        builder.Property(p => p.CopyrightNotice).HasMaxLength(StudioProject.CopyrightMaxLength).IsRequired();
        builder.Property(p => p.Arranger).HasMaxLength(StudioProject.ArrangerMaxLength).IsRequired();
        builder.Property(p => p.Format).HasMaxLength(20).IsRequired();
        builder.Property(p => p.Lyrics).HasMaxLength(StudioProject.LyricsMaxLength).IsRequired();
        builder.Property(p => p.SourceUrl).HasMaxLength(StudioProject.SourceUrlMaxLength);
        builder.Property(p => p.SourceFileName).HasMaxLength(StudioProject.FileNameMaxLength);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(p => p.StatusDetail).HasMaxLength(StudioProject.DetailMaxLength);
        builder.Property(p => p.WorkerJobId).HasMaxLength(64);
        builder.Property(p => p.ArrangedFormat).HasMaxLength(20);
        builder.HasIndex(p => p.UpdatedAtUtc);
    }
}
