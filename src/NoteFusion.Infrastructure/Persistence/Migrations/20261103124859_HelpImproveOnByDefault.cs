using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HelpImproveOnByDefault : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // "Help improve NoteFusion" is on by default: every account that never chose takes the default. One that turned
            // it off (HelpImproveChangedAtUtc set) keeps its choice.
            migrationBuilder.Sql("""UPDATE users SET "HelpImprove" = TRUE WHERE "HelpImproveChangedAtUtc" IS NULL;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""UPDATE users SET "HelpImprove" = FALSE WHERE "HelpImproveChangedAtUtc" IS NULL;""");
        }
    }
}
