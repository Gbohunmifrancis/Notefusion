using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="EmailBroadcast"/>: one row per "Send to everyone". No foreign key to the admin who sent it: like the
/// audit log, the row keeps their email and outlives them.
/// </summary>
public sealed class EmailBroadcastConfiguration : IEntityTypeConfiguration<EmailBroadcast>
{
    public void Configure(EntityTypeBuilder<EmailBroadcast> builder)
    {
        builder.ToTable("email_broadcasts");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();

        builder.Property(b => b.TemplateKey).HasMaxLength(EmailBroadcast.TemplateKeyMaxLength).IsRequired();
        builder.Property(b => b.ImageKey).HasMaxLength(EmailBroadcast.ImageKeyMaxLength);
        builder.Property(b => b.Subject).HasMaxLength(EmailBroadcast.SubjectMaxLength).IsRequired();
        builder.Property(b => b.Heading).HasMaxLength(EmailBroadcast.HeadingMaxLength).IsRequired();
        builder.Property(b => b.Body).HasMaxLength(EmailBroadcast.BodyMaxLength).IsRequired();
        builder.Property(b => b.CreatedByEmail).HasMaxLength(EmailBroadcast.EmailMaxLength).IsRequired();
        builder.Property(b => b.StoppedByEmail).HasMaxLength(EmailBroadcast.EmailMaxLength);

        // The console lists the newest; Send looks for the same template's last one.
        builder.HasIndex(b => new { b.TemplateKey, b.CreatedAtUtc });
    }
}

/// <summary>
/// Maps <see cref="EmailBroadcastRecipient"/>. Unique (broadcast, account): one copy each, so a second insert for the
/// same person fails. Rows go with the account (cascade), like its offer emails, and with the broadcast.
/// </summary>
public sealed class EmailBroadcastRecipientConfiguration : IEntityTypeConfiguration<EmailBroadcastRecipient>
{
    public void Configure(EntityTypeBuilder<EmailBroadcastRecipient> builder)
    {
        builder.ToTable("email_broadcast_recipients");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.SkipReason).HasConversion<string>().HasMaxLength(24);
        builder.Property(r => r.LastError).HasMaxLength(EmailBroadcastRecipient.ErrorMaxLength);

        builder.HasOne<EmailBroadcast>().WithMany().HasForeignKey(r => r.BroadcastId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => new { r.BroadcastId, r.UserId }).IsUnique();
        // The worker reads a send's queue; the progress counts read it by status.
        builder.HasIndex(r => new { r.BroadcastId, r.Status });
    }
}
