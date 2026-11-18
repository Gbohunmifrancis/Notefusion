using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>Maps <see cref="LiveSolfaSession"/>: Live Tonic Solfa's meter, read per account and local day, gone with the account.</summary>
public sealed class LiveSolfaSessionConfiguration : IEntityTypeConfiguration<LiveSolfaSession>
{
    public void Configure(EntityTypeBuilder<LiveSolfaSession> builder)
    {
        builder.ToTable("live_solfa_sessions");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.LocalDate).IsRequired();
        builder.Property(s => s.StartedAtUtc).IsRequired();
        builder.Property(s => s.LastBeatAtUtc).IsRequired();
        builder.Ignore(s => s.Running);
        builder.Ignore(s => s.RunOut);

        // The day's use: one account's sessions on one day.
        builder.HasIndex(s => new { s.UserId, s.LocalDate });

        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
