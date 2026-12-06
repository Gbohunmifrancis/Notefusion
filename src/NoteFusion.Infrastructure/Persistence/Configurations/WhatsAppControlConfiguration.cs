using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="WhatsAppControl"/>: the bot's console switches, one row.</summary>
public sealed class WhatsAppControlConfiguration : IEntityTypeConfiguration<WhatsAppControl>
{
    public void Configure(EntityTypeBuilder<WhatsAppControl> builder)
    {
        builder.ToTable("whatsapp_controls");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.UpdatedByEmail).HasMaxLength(WhatsAppControl.EmailMaxLength);
        builder.Property(c => c.UpdatedAtUtc).IsRequired();
    }
}
