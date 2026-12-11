using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddServiceIncidents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "service_incidents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ServiceName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Detail = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    LastDetail = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    AlertedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RecoveryAlertedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service_incidents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_service_incidents_ServiceKey_EndedAtUtc",
                table: "service_incidents",
                columns: new[] { "ServiceKey", "EndedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_service_incidents_StartedAtUtc",
                table: "service_incidents",
                column: "StartedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "service_incidents");
        }
    }
}
