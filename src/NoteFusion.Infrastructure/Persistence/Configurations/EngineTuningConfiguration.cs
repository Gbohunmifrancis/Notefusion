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
