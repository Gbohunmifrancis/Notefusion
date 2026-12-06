using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

public sealed class ReferralWeekConfiguration : IEntityTypeConfiguration<ReferralWeek>
{
    public void Configure(EntityTypeBuilder<ReferralWeek> builder)
    {
        builder.ToTable("referral_weeks");
        builder.HasKey(w => w.Id);
        builder.HasIndex(w => new { w.ReferrerId, w.Number }).IsUnique();
        builder.HasIndex(w => new { w.ReferrerId, w.GrantedAtUtc });
        builder.HasOne<User>().WithMany().HasForeignKey(w => w.ReferrerId).OnDelete(DeleteBehavior.Cascade);
    }
}
