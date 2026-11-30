using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The 3/4 threshold's default moved from 1.1 to 1.05, the tuner's floor: on the hymn corpus it writes more 3/4 tunes
    /// in 3/4 (held-out meter.exact 0.786 to 0.800, bars all right 0.661 to 0.675) and no sung, played or song take lies
    /// between the two. The stored setting is what every job is sent, so it is lowered with it. Only lowered: a value the
    /// tuner already brought under 1.1 stands. From here the daily tuning moves it as before.
    /// </summary>
    public partial class LowerTripleLiftTo105 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE engine_tunings
                SET "Previous" = "Value", "Value" = 1.05, "UpdatedAtUtc" = now(),
                    "Reason" = 'Set to 1.05 with the new default: on the hymn corpus it writes more 3/4 tunes in 3/4 (held out 0.786 to 0.800).'
                WHERE "Name" = 'triple_lift' AND "Value" >= 1.1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE engine_tunings SET "Value" = "Previous"
                WHERE "Name" = 'triple_lift' AND "Value" = 1.05 AND "Reason" LIKE 'Set to 1.05 with the new default%';
                """);
        }
    }
}
