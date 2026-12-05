using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="ChoirLead"/>. The website is a lead's identity (unique: the startup seed adds only websites not yet
/// held); a published contact inbox is unique where there is one.
/// </summary>
public sealed class ChoirLeadConfiguration : IEntityTypeConfiguration<ChoirLead>
{
    public void Configure(EntityTypeBuilder<ChoirLead> builder)
    {
        builder.ToTable("choir_leads");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();

        builder.Property(l => l.Name).HasMaxLength(ChoirLead.NameMaxLength).IsRequired();
        builder.Property(l => l.Type).HasMaxLength(ChoirLead.TypeMaxLength);
        builder.Property(l => l.City).HasMaxLength(ChoirLead.CityMaxLength);
        builder.Property(l => l.Country).HasMaxLength(ChoirLead.CountryMaxLength).IsRequired();
        builder.Property(l => l.Region).HasMaxLength(ChoirLead.RegionMaxLength).IsRequired();
        builder.Property(l => l.Priority).HasMaxLength(ChoirLead.PriorityMaxLength).IsRequired();
        builder.Property(l => l.Sings).HasMaxLength(ChoirLead.SingsMaxLength);
        builder.Property(l => l.TonicSolfa).HasMaxLength(ChoirLead.TonicSolfaMaxLength);
        builder.Property(l => l.Size).HasMaxLength(ChoirLead.SizeMaxLength);
        builder.Property(l => l.Website).HasMaxLength(ChoirLead.UrlMaxLength).IsRequired();
        builder.Property(l => l.ContactPage).HasMaxLength(ChoirLead.UrlMaxLength);
        builder.Property(l => l.Fit).HasMaxLength(ChoirLead.FitMaxLength);
        builder.Property(l => l.Email).HasMaxLength(ChoirLead.EmailMaxLength);
        builder.Property(l => l.EmailFoundOn).HasMaxLength(ChoirLead.UrlMaxLength);
        builder.Property(l => l.Language).HasMaxLength(ChoirLead.LanguageMaxLength);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(l => l.Notes).HasMaxLength(ChoirLead.NotesMaxLength);

        builder.HasIndex(l => l.Website).IsUnique();
        builder.HasIndex(l => l.Email).IsUnique().HasFilter("\"Email\" IS NOT NULL");
    }
}
