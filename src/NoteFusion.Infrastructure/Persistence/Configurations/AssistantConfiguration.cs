using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="AssistantConversation"/>: gone with the account.</summary>
public sealed class AssistantConversationConfiguration : IEntityTypeConfiguration<AssistantConversation>
{
    public void Configure(EntityTypeBuilder<AssistantConversation> builder)
    {
        builder.ToTable("assistant_conversations");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Title).HasMaxLength(AssistantConversation.TitleMaxLength).IsRequired();
        builder.Property(c => c.Summary).HasMaxLength(AssistantConversation.SummaryMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(c => new { c.UserId, c.UpdatedAtUtc });
    }
}

/// <summary>
/// Maps <see cref="AssistantTurn"/>: gone with its conversation and the account. Its status is a concurrency token, so every
/// write lands only on the status it was read with: the worker's claim takes a turn only while it is still queued, and a runner's
/// late answer cannot overwrite a turn the sweep has already failed (the save throws instead).
/// </summary>
public sealed class AssistantTurnConfiguration : IEntityTypeConfiguration<AssistantTurn>
{
    public void Configure(EntityTypeBuilder<AssistantTurn> builder)
    {
        builder.ToTable("assistant_turns");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Text).HasMaxLength(AssistantTurn.TextMaxLength).IsRequired();
        builder.Property(t => t.Stage).HasMaxLength(AssistantTurn.StageMaxLength);
        builder.Property(t => t.ToolsUsed).HasMaxLength(AssistantTurn.ToolsMaxLength).IsRequired();
        builder.Property(t => t.PageJobId).HasMaxLength(100);
        builder.Property(t => t.PageUploadKey).HasMaxLength(300);
        builder.Property(t => t.PageMediaType).HasMaxLength(100);
        builder.Property(t => t.ErrorCode).HasMaxLength(100);
        builder.Property(t => t.Effort).HasMaxLength(20).IsRequired();
        builder.Property(t => t.DeviceFingerprint).HasMaxLength(200);
        builder.Property(t => t.Status).HasConversion<int>().IsConcurrencyToken();
        builder.Property(t => t.Pool).HasConversion<int>();
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AssistantConversation>().WithMany().HasForeignKey(t => t.ConversationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => new { t.ConversationId, t.Index }).IsUnique();
        builder.HasIndex(t => new { t.UserId, t.Status });
        builder.HasIndex(t => new { t.UserId, t.CreatedAtUtc });
        // The worker's looks (queued and running turns, every few seconds while any runs) and the sweep's stalled ones.
        builder.HasIndex(t => new { t.Status, t.CreatedAtUtc });
        // A free account's credits are counted per phone too (AssistantCredits): the Free pool's turns on one device.
        builder.HasIndex(t => new { t.Pool, t.DeviceFingerprint });
    }
}

/// <summary>Maps <see cref="AssistantProposal"/>: gone with the account.</summary>
public sealed class AssistantProposalConfiguration : IEntityTypeConfiguration<AssistantProposal>
{
    public void Configure(EntityTypeBuilder<AssistantProposal> builder)
    {
        builder.ToTable("assistant_proposals");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.EditsJson).IsRequired();
        builder.Property(p => p.Reason).HasMaxLength(AssistantProposal.ReasonMaxLength).IsRequired();
        builder.Property(p => p.Status).HasConversion<int>();
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(p => p.TurnId);
    }
}

/// <summary>Maps <see cref="AssistantRestriction"/>: one row per account, gone with the account.</summary>
public sealed class AssistantRestrictionConfiguration : IEntityTypeConfiguration<AssistantRestriction>
{
    public void Configure(EntityTypeBuilder<AssistantRestriction> builder)
    {
        builder.ToTable("assistant_restrictions");
        builder.HasKey(r => r.UserId);
        builder.Property(r => r.UserId).ValueGeneratedNever();
        builder.Property(r => r.Reason).HasMaxLength(AssistantRestriction.ReasonMaxLength);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
