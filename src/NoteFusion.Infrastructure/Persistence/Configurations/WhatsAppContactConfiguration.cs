using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="WhatsAppContact"/>: one row per WhatsApp user, unique by Meta's user id. The link to an account is
/// let go (set null), not the row, when the account is erased: the contact is a WhatsApp user, not part of the account.
/// </summary>
public sealed class WhatsAppContactConfiguration : IEntityTypeConfiguration<WhatsAppContact>
{
    public void Configure(EntityTypeBuilder<WhatsAppContact> builder)
    {
        builder.ToTable("whatsapp_contacts");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.UserKey).IsRequired().HasMaxLength(WhatsAppContact.UserKeyMaxLength);
        builder.Property(c => c.WaId).HasMaxLength(WhatsAppContact.WaIdMaxLength);
        builder.Property(c => c.Name).HasMaxLength(WhatsAppContact.NameMaxLength);
        builder.Property(c => c.LinkTokenHash).HasMaxLength(64);
        builder.Property(c => c.CreatedAtUtc).IsRequired();
        builder.Ignore(c => c.OptedOut);
        builder.Ignore(c => c.WantsReminders);
        builder.Ignore(c => c.WantsSecurityCodes);
        builder.Ignore(c => c.Blocked);
        builder.Property(c => c.BlockedReason).HasMaxLength(WhatsAppContact.BlockedReasonMaxLength);

        builder.HasIndex(c => c.UserKey).IsUnique();
        // A link opened from the chat finds its contact by the token's hash.
        builder.HasIndex(c => c.LinkTokenHash);
        builder.HasIndex(c => c.UserId);

        builder.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.SetNull);

        // A link waiting for the number's code: let go with the account, like the link itself.
        builder.Property(c => c.PendingLinkCodeHash).HasMaxLength(64);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.PendingLinkUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
