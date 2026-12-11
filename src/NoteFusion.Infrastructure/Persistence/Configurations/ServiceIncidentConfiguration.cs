using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="ServiceIncident"/>: the Status page's outages, read by service and by time.</summary>
public sealed class ServiceIncidentConfiguration : IEntityTypeConfiguration<ServiceIncident>
{
    public void Configure(EntityTypeBuilder<ServiceIncident> builder)
    {
        builder.ToTable("service_incidents");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.ServiceKey).HasMaxLength(ServiceIncident.KeyMaxLength).IsRequired();
        builder.Property(i => i.ServiceName).HasMaxLength(ServiceIncident.NameMaxLength).IsRequired();
        builder.Property(i => i.Status).HasMaxLength(16).IsRequired();
        builder.Property(i => i.Detail).HasMaxLength(ServiceIncident.DetailMaxLength).IsRequired();
        builder.Property(i => i.LastDetail).HasMaxLength(ServiceIncident.DetailMaxLength).IsRequired();
        builder.Ignore(i => i.IsOpen);
        builder.HasIndex(i => new { i.ServiceKey, i.EndedAtUtc });
        builder.HasIndex(i => i.StartedAtUtc);
    }
}
