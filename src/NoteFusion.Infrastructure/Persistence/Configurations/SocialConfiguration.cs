using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="SocialConnection"/>: one row per platform (unique), its tokens encrypted.</summary>
public sealed class SocialConnectionConfiguration : IEntityTypeConfiguration<SocialConnection>
{
    public void Configure(EntityTypeBuilder<SocialConnection> builder)
    {
        builder.ToTable("social_connections");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Platform).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.AccountId).HasMaxLength(64).IsRequired();
        builder.Property(c => c.Handle).HasMaxLength(100).IsRequired();
        builder.Property(c => c.AccessTokenCipher).HasMaxLength(2048).IsRequired();
        builder.Property(c => c.RefreshTokenCipher).HasMaxLength(2048);
        builder.Property(c => c.Scopes).HasMaxLength(300).IsRequired();
        builder.Property(c => c.LastError).HasMaxLength(SocialConnection.ErrorMaxLength);
        builder.HasIndex(c => c.Platform).IsUnique();
    }
}

/// <summary>
/// Maps <see cref="SocialPost"/> (its media a JSON column) and its <see cref="SocialPostTarget"/>s, one per platform
/// (unique per post), deleted with it. No foreign key to the admin who made it: like the audit log, it outlives them.
/// </summary>
public sealed class SocialPostConfiguration : IEntityTypeConfiguration<SocialPost>
{
    public void Configure(EntityTypeBuilder<SocialPost> builder)
    {
        builder.ToTable("social_posts");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Caption).HasMaxLength(SocialPost.CaptionMaxLength).IsRequired();
        builder.Property(p => p.MediaJson).IsRequired();
        builder.Ignore(p => p.Media);
        builder.Ignore(p => p.Settled);
        builder.Ignore(p => p.IsReady);
        builder.HasIndex(p => p.ScheduledAtUtc);
        builder.Property(p => p.Automatic).HasDefaultValue(false);
        builder.HasIndex(p => p.CreatedAtUtc);

        builder.HasMany(p => p.Targets).WithOne().HasForeignKey(t => t.PostId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Targets).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class SocialPostTargetConfiguration : IEntityTypeConfiguration<SocialPostTarget>
{
    public void Configure(EntityTypeBuilder<SocialPostTarget> builder)
    {
        builder.ToTable("social_post_targets");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Platform).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(t => t.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(t => t.WorkId).HasMaxLength(128);
        builder.Property(t => t.ChildIds).HasMaxLength(1024);
        builder.Property(t => t.ExternalId).HasMaxLength(128);
        builder.Property(t => t.Permalink).HasMaxLength(300);
        builder.Property(t => t.Error).HasMaxLength(SocialPostTarget.ErrorMaxLength);
        builder.HasIndex(t => new { t.PostId, t.Platform }).IsUnique();
        builder.HasIndex(t => t.Status);
    }
}
