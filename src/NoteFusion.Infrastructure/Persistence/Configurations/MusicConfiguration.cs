using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="MusicSong"/>: gone with the account. Its status is a concurrency token, so a worker that lost its place cannot overwrite.</summary>
public sealed class MusicSongConfiguration : IEntityTypeConfiguration<MusicSong>
{
    public void Configure(EntityTypeBuilder<MusicSong> builder)
    {
        builder.ToTable("music_songs");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.RequestJson).IsRequired();
        builder.Property(s => s.Title).HasMaxLength(MusicSong.TitleMaxLength);
        builder.Property(s => s.AudioKey).HasMaxLength(MusicSong.KeyMaxLength);
        builder.Property(s => s.ProviderSongId).HasMaxLength(MusicSong.CodeMaxLength);
        builder.Property(s => s.JobId).HasMaxLength(MusicSong.CodeMaxLength);
        builder.Property(s => s.FailureCode).HasMaxLength(MusicSong.CodeMaxLength);
        builder.Property(s => s.DeviceFingerprint).HasMaxLength(200);
        builder.Property(s => s.Generations).HasDefaultValue(0);
        builder.Property(s => s.Trial).HasDefaultValue(false);
        builder.Property(s => s.StepErrors).HasDefaultValue(0);
        builder.Property(s => s.Status).HasConversion<int>().IsConcurrencyToken();
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(s => new { s.UserId, s.CreatedAtUtc });
        // The worker's look at what is waiting or moving, and the allowance's count per device.
        builder.HasIndex(s => new { s.Status, s.CreatedAtUtc });
        builder.HasIndex(s => s.DeviceFingerprint);
    }
}

/// <summary>Maps <see cref="MusicGroove"/>: gone with the account only; it outlives its sheet.</summary>
public sealed class MusicGrooveConfiguration : IEntityTypeConfiguration<MusicGroove>
{
    public void Configure(EntityTypeBuilder<MusicGroove> builder)
    {
        builder.ToTable("music_grooves");
        builder.HasKey(g => g.Id);
        builder.Property(g => g.Id).ValueGeneratedNever();
        builder.Property(g => g.Feel).HasMaxLength(60).IsRequired();
        builder.Property(g => g.FeelText).HasMaxLength(MusicGroove.FeelTextMaxLength);
        builder.Property(g => g.Meter).HasMaxLength(10).IsRequired();
        builder.Property(g => g.AudioKey).HasMaxLength(Transcription.BackingKeyMaxLength);
        builder.Property(g => g.FailureCode).HasMaxLength(100);
        builder.Property(g => g.DeviceFingerprint).HasMaxLength(200);
        builder.Property(g => g.Generations).HasDefaultValue(0);
        builder.Property(g => g.Trial).HasDefaultValue(false);
        builder.Property(g => g.Status).HasConversion<int>().IsConcurrencyToken();
        builder.HasOne<User>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        // No foreign key to the sheet: the row is the account's count of grooves made and outlives the sheet (a delete, a Save
        // replacing the filed copy); it goes with the account.
        builder.HasIndex(g => new { g.UserId, g.CreatedAtUtc });
        builder.HasIndex(g => new { g.Status, g.CreatedAtUtc });
        builder.HasIndex(g => g.TranscriptionId);
        builder.HasIndex(g => g.DeviceFingerprint);
    }
}
