using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The 3/4 threshold's default moved from 1.2 to 1.1 (the hymn corpus wrote too many 3/4 tunes in 4/4), and the stored
    /// setting is what every job is sent, so it is lowered with it. Only lowered: a value the tuner already brought under
    /// 1.1 from what owners changed stands. From here the daily tuning moves it as before.
    /// </summary>
    public partial class LowerTripleLift : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE engine_tunings
                SET "Previous" = "Value", "Value" = 1.1, "UpdatedAtUtc" = now(),
                    "Reason" = 'Set to 1.1 with the new default: on the hymn corpus it writes more 3/4 tunes in 3/4 and no 4/4 tune held out in 3/4.'
                WHERE "Name" = 'triple_lift' AND "Value" > 1.1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE engine_tunings SET "Value" = "Previous"
                WHERE "Name" = 'triple_lift' AND "Value" = 1.1 AND "Reason" LIKE 'Set to 1.1 with the new default%';
                """);
        }
    }
}
