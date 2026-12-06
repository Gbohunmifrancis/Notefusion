using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="WhatsAppMessage"/>: Meta's message id unique (a redelivered webhook stores nothing twice; null for an
/// outgoing row Meta gave no id), read by status for the worker's queue, by contact and time for the hourly cap, and by
/// job id. Gone with the contact.
/// </summary>
public sealed class WhatsAppMessageConfiguration : IEntityTypeConfiguration<WhatsAppMessage>
{
    public void Configure(EntityTypeBuilder<WhatsAppMessage> builder)
    {
        builder.ToTable("whatsapp_messages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Direction).HasConversion<string>().HasMaxLength(8).IsRequired();
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(m => m.WaMessageId).HasMaxLength(WhatsAppMessage.WaMessageIdMaxLength);
        builder.Property(m => m.RepliedToWaMessageId).HasMaxLength(WhatsAppMessage.RepliedToWaMessageIdMaxLength);
        builder.Property(m => m.Type).IsRequired().HasMaxLength(WhatsAppMessage.TypeMaxLength);
        builder.Property(m => m.Text).HasMaxLength(WhatsAppMessage.TextMaxLength);
        builder.Property(m => m.MediaId).HasMaxLength(WhatsAppMessage.MediaIdMaxLength);
        builder.Property(m => m.MimeType).HasMaxLength(WhatsAppMessage.MimeTypeMaxLength);
        builder.Property(m => m.FileName).HasMaxLength(WhatsAppMessage.FileNameMaxLength);
        builder.Property(m => m.JobId).HasMaxLength(WhatsAppMessage.JobIdMaxLength);
        builder.Property(m => m.Error).HasMaxLength(WhatsAppMessage.ErrorMaxLength);
        builder.Property(m => m.CreatedAtUtc).IsRequired();

        builder.HasIndex(m => m.WaMessageId).IsUnique();
        builder.HasIndex(m => new { m.Status, m.CreatedAtUtc });
        builder.HasIndex(m => new { m.ContactId, m.CreatedAtUtc });
        builder.HasIndex(m => m.JobId);
        // WhatsApp's day of previews for unlinked numbers (WhatsAppLimits.PreviewsBusyAsync).
        builder.HasIndex(m => new { m.IsPreview, m.CreatedAtUtc });

        builder.HasOne<WhatsAppContact>().WithMany().HasForeignKey(m => m.ContactId).OnDelete(DeleteBehavior.Cascade);
    }
}
