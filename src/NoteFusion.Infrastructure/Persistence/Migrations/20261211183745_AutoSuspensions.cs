using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutoSuspensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "auto_suspensions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Evidence = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    OtherUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SuspendedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_auto_suspensions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_auto_suspensions_users_OtherUserId",
                        column: x => x.OtherUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_auto_suspensions_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_auto_suspensions_OtherUserId",
                table: "auto_suspensions",
                column: "OtherUserId");

            migrationBuilder.CreateIndex(
                name: "IX_auto_suspensions_SuspendedAtUtc",
                table: "auto_suspensions",
                column: "SuspendedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_auto_suspensions_UserId_Reason",
                table: "auto_suspensions",
                columns: new[] { "UserId", "Reason" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "auto_suspensions");
        }
    }
}
