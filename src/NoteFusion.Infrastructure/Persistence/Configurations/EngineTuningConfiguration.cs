using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class EngineTuningConfiguration : IEntityTypeConfiguration<EngineTuning>
{
    public void Configure(EntityTypeBuilder<EngineTuning> builder)
    {
        builder.ToTable("engine_tunings");
        builder.HasKey(t => t.Name);
        builder.Property(t => t.Name).HasMaxLength(EngineTuning.NameMaxLength);
        builder.Property(t => t.Reason).HasMaxLength(EngineTuning.ReasonMaxLength).IsRequired();
    }
}

public sealed class EngineSampleConfiguration : IEntityTypeConfiguration<EngineSample>
{
    public void Configure(EntityTypeBuilder<EngineSample> builder)
    {
        builder.ToTable("engine_samples");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.JobId).HasMaxLength(100).IsRequired();
        builder.Property(s => s.StorageKey).HasMaxLength(200).IsRequired();
        builder.Property(s => s.ContentType).HasMaxLength(EngineSample.ContentTypeMaxLength).IsRequired();
        builder.Property(s => s.Issue).HasMaxLength(EngineSample.IssueMaxLength);
        builder.HasIndex(s => s.JobId).IsUnique();
        builder.HasIndex(s => s.KeepUntilUtc);
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
