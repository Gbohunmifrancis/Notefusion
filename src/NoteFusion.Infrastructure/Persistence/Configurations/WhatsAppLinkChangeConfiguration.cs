using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="WhatsAppLinkChange"/>: read by account, newest first (the clients' last change), and by the notices
/// still waiting. Gone with the account; a contact it names may be gone first, so that is no foreign key.
/// </summary>
public sealed class WhatsAppLinkChangeConfiguration : IEntityTypeConfiguration<WhatsAppLinkChange>
{
    public void Configure(EntityTypeBuilder<WhatsAppLinkChange> builder)
    {
        builder.ToTable("whatsapp_link_changes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.By).HasConversion<string>().HasMaxLength(8).IsRequired();
        builder.Property(c => c.Number).IsRequired().HasMaxLength(WhatsAppLinkChange.NumberMaxLength);
        builder.Property(c => c.PreviousNumber).HasMaxLength(WhatsAppLinkChange.NumberMaxLength);
        builder.Property(c => c.AtUtc).IsRequired();

        builder.HasIndex(c => new { c.UserId, c.AtUtc });
        builder.HasIndex(c => c.NoticeSentAtUtc);

        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
