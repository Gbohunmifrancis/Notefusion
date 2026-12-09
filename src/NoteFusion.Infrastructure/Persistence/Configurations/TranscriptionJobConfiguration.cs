using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="TranscriptionJob"/>. Every index here exists for a query on a hot path: the unique
/// one because every poll looks a job up by its ML id, the composite one because every submit counts
/// how much of the caller's free allowance is gone, and the filtered one because the completion sweep
/// runs every few seconds.
/// </summary>
public sealed class TranscriptionJobConfiguration : IEntityTypeConfiguration<TranscriptionJob>
{
    public void Configure(EntityTypeBuilder<TranscriptionJob> builder)
    {
        builder.ToTable("transcription_jobs");

        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).ValueGeneratedNever();

        // 100 chars matches Transcription.SourceJobId, which stores the same value.
        builder.Property(j => j.JobId).HasMaxLength(100).IsRequired();
        builder.HasIndex(j => j.JobId).IsUnique();

        builder.Property(j => j.UserId).IsRequired();
        builder.Property(j => j.CreatedAtUtc).IsRequired();

        builder.HasIndex(j => new { j.UserId, j.TrialConsumedAtUtc });

        // Song credits are counted per account per month, over link jobs only.
        builder.Property(j => j.Kind).HasDefaultValue(Core.Enums.TranscriptionJobKind.Upload);
        builder.Property(j => j.WasPro).HasDefaultValue(false);
        // A free-tier job run on a bought transcription (TrialUsage counts those per account, apart from free ones).
        builder.Property(j => j.PaidByCredit).HasDefaultValue(false);

        // The trial (FreeTrial): counted ever per account, inbox, device and address, so the address is indexed.
        builder.Property(j => j.IsTrial).HasDefaultValue(false);

        // Pay per song: how much of the sheet the owner sees, the free part banked beside the result, and the credit that opened it.
        builder.Property(j => j.Access).HasDefaultValue(Core.Enums.SongAccess.Legacy);
        // Trim, once, for a song a free account unlocked with a credit: the trimmed job names its source (a JobId).
        builder.Property(j => j.TrimOfJobId).HasMaxLength(100);
        // The written song this job reads (Write a song): none for every other job; the song may go first.
        builder.Property(j => j.MusicSongId);
        builder.Property(j => j.TrialAddress).HasMaxLength(TranscriptionJob.TrialAddressMaxLength);
        builder.HasIndex(j => j.TrialAddress).HasFilter("\"TrialAddress\" IS NOT NULL");
        builder.HasIndex(j => new { j.UserId, j.Kind, j.SongCreditConsumedAtUtc });

        // The choir song pool is counted per choir per month. No foreign key: a job is a ledger row and keeps
        // its pool after the choir is gone.
        builder.HasIndex(j => new { j.ChoirId, j.SongCreditConsumedAtUtc });

        // 64 exactly: SHA-256 hex out of RequestDeviceFingerprint. Indexed alongside the trial column for
        // the same reason the pair above is — the submit gate counts by device on every free submission.
        builder.Property(j => j.DeviceFingerprint).HasMaxLength(64);
        builder.HasIndex(j => new { j.DeviceFingerprint, j.TrialConsumedAtUtc });

        // "JOB_LOST" today (TranscriptionJob.LostCode); room for a few more codes.
        builder.Property(j => j.FailureCode).HasMaxLength(32);
        builder.Property(j => j.TitleHint).HasMaxLength(TranscriptionJob.TitleHintMaxLength);

        // A repeated submit with the same key from the same account is handed the same job. Unique per account
        // (two accounts may send the same key and never collide), and filtered: most rows have none.
        builder.Property(j => j.IdempotencyKey).HasMaxLength(TranscriptionJob.IdempotencyKeyMaxLength);
        builder.HasIndex(j => new { j.UserId, j.IdempotencyKey })
            .IsUnique()
            .HasFilter("\"IdempotencyKey\" IS NOT NULL");

        // Unbounded: a transcription of a long recording is a few hundred KB of MusicXML and note
        // data, and there is no sensible cap to impose that the ML service does not already impose.
        builder.Property(j => j.ResultJson);

        // Filtered so the index holds only open jobs — a handful at any moment — rather than a row
        // for every transcription ever run. The sweep's predicate is exactly this filter plus an age
        // cutoff on CreatedAtUtc, which is why that column is the one indexed under it.
        builder.HasIndex(j => j.CreatedAtUtc)
            .HasFilter("\"SettledAtUtc\" IS NULL");

        // Every job by when it was submitted, settled or not: the console's alerts (every 30 to 60 s), its live feed
        // and the library's filing sweep each read a recent window of them, which the open-jobs index cannot serve.
        builder.HasIndex(j => j.CreatedAtUtc, "IX_transcription_jobs_CreatedAtUtc_All");
    }
}
