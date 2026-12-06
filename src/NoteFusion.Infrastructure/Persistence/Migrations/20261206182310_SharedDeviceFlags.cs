using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SharedDeviceFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "account_devices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FirstSeenAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_account_devices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_account_devices_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "shared_device_flags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OtherUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SameName = table.Column<bool>(type: "boolean", nullable: false),
                    DetectedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Quiet = table.Column<bool>(type: "boolean", nullable: false),
                    NotifiedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shared_device_flags", x => x.Id);
                    table.ForeignKey(
                        name: "FK_shared_device_flags_users_OtherUserId",
                        column: x => x.OtherUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_shared_device_flags_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_app_events_DeviceHash",
                table: "app_events",
                column: "DeviceHash");

            migrationBuilder.CreateIndex(
                name: "IX_account_devices_DeviceHash",
                table: "account_devices",
                column: "DeviceHash");

            migrationBuilder.CreateIndex(
                name: "IX_account_devices_FirstSeenAtUtc",
                table: "account_devices",
                column: "FirstSeenAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_account_devices_UserId_DeviceHash",
                table: "account_devices",
                columns: new[] { "UserId", "DeviceHash" });

            migrationBuilder.CreateIndex(
                name: "IX_shared_device_flags_NotifiedAtUtc",
                table: "shared_device_flags",
                column: "NotifiedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_shared_device_flags_OtherUserId",
                table: "shared_device_flags",
                column: "OtherUserId");

            migrationBuilder.CreateIndex(
                name: "IX_shared_device_flags_UserId_OtherUserId",
                table: "shared_device_flags",
                columns: new[] { "UserId", "OtherUserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_devices");

            migrationBuilder.DropTable(
                name: "shared_device_flags");

            migrationBuilder.DropIndex(
                name: "IX_app_events_DeviceHash",
                table: "app_events");
        }
    }
}
