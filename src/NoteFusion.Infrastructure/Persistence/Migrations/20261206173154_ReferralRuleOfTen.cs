using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReferralRuleOfTen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // An invited account rewarded under the old rule (a week each) is counted, transcribed when it was rewarded,
            // and marked paid alone, so it still counts for its choir's month but never again towards a week.
            migrationBuilder.RenameColumn(
                name: "ReferralRewardedAtUtc",
                table: "users",
                newName: "ReferralCountedAtUtc");

            migrationBuilder.AddColumn<DateTime>(
                name: "ReferralTranscribedAtUtc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReferralFrozenAtUtc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReferralFrozenReason",
                table: "users",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReferralPaidOnOldRule",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(
                "UPDATE users SET \"ReferralPaidOnOldRule\" = TRUE, \"ReferralTranscribedAtUtc\" = \"ReferralCountedAtUtc\" " +
                "WHERE \"ReferralCountedAtUtc\" IS NOT NULL;");

            migrationBuilder.CreateTable(
                name: "referral_weeks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReferrerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    GrantedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_referral_weeks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_referral_weeks_users_ReferrerId",
                        column: x => x.ReferrerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_referral_weeks_ReferrerId_GrantedAtUtc",
                table: "referral_weeks",
                columns: new[] { "ReferrerId", "GrantedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_referral_weeks_ReferrerId_Number",
                table: "referral_weeks",
                columns: new[] { "ReferrerId", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "referral_weeks");

            migrationBuilder.DropColumn(
                name: "ReferralTranscribedAtUtc",
                table: "users");

            migrationBuilder.DropColumn(
                name: "ReferralFrozenAtUtc",
                table: "users");

            migrationBuilder.DropColumn(
                name: "ReferralFrozenReason",
                table: "users");

            migrationBuilder.DropColumn(
                name: "ReferralPaidOnOldRule",
                table: "users");

            migrationBuilder.RenameColumn(
                name: "ReferralCountedAtUtc",
                table: "users",
                newName: "ReferralRewardedAtUtc");
        }
    }
}
