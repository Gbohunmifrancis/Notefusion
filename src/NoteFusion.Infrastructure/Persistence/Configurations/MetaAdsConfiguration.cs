using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="MetaAdClick"/>: found by visitor, gone with the account it was tied to.</summary>
public sealed class MetaAdClickConfiguration : IEntityTypeConfiguration<MetaAdClick>
{
    public void Configure(EntityTypeBuilder<MetaAdClick> builder)
    {
        builder.ToTable("meta_ad_clicks");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.VisitorId).HasMaxLength(MetaAdClick.VisitorIdMaxLength).IsRequired();
        builder.Property(c => c.Fbc).HasMaxLength(MetaAdClick.ClickIdMaxLength).IsRequired();
        builder.Property(c => c.UserAgent).HasMaxLength(MetaAdClick.UserAgentMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.VisitorId, c.ClickedAtUtc });
        builder.HasIndex(c => c.UserId);
        builder.HasIndex(c => c.ClickedAtUtc);
    }
}

/// <summary>Maps <see cref="MetaConversion"/>: one per thing that happened, gone with the account.</summary>
public sealed class MetaConversionConfiguration : IEntityTypeConfiguration<MetaConversion>
{
    public void Configure(EntityTypeBuilder<MetaConversion> builder)
    {
        builder.ToTable("meta_conversions");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Currency).HasMaxLength(3);
        builder.Property(c => c.ContentName).HasMaxLength(MetaConversion.ContentNameMaxLength);
        builder.Property(c => c.Error).HasMaxLength(MetaConversion.ErrorMaxLength);
        builder.Ignore(c => c.IsDue);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.Kind, c.SourceId }).IsUnique();
        builder.HasIndex(c => c.SentAtUtc);
    }
}
