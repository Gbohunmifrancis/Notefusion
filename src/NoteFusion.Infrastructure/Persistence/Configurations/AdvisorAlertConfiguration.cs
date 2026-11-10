using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class AdvisorAlertConfiguration : IEntityTypeConfiguration<AdvisorAlert>
{
    public void Configure(EntityTypeBuilder<AdvisorAlert> builder)
    {
        builder.ToTable("advisor_alerts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Kind).HasMaxLength(40).IsRequired();
        builder.Property(a => a.Key).HasMaxLength(AdvisorAlert.KeyMaxLength).IsRequired();
        builder.Property(a => a.Title).HasMaxLength(AdvisorAlert.TitleMaxLength).IsRequired();
        builder.Property(a => a.Detail).HasMaxLength(AdvisorAlert.DetailMaxLength).IsRequired();
        builder.Property(a => a.NextStep).HasMaxLength(AdvisorAlert.NextStepMaxLength).IsRequired();
        builder.Property(a => a.Url).HasMaxLength(200).IsRequired();
        // The same thing is told once: the watch's claim.
        builder.HasIndex(a => a.Key).IsUnique();
        builder.HasIndex(a => a.CreatedAtUtc);
        // A person's alert goes with its account.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
