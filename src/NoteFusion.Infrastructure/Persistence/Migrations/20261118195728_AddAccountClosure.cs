using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Closing an account keeps it 30 days before it is erased, and an admin can restore it in that time or place a legal
    /// hold that keeps it until lifted: when the owner closed it, and the hold's date and reason.
    /// </summary>
    public partial class AddAccountClosure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAtUtc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LegalHoldAtUtc",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegalHoldReason",
                table: "users",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClosedAtUtc",
                table: "users");

            migrationBuilder.DropColumn(
                name: "LegalHoldAtUtc",
                table: "users");

            migrationBuilder.DropColumn(
                name: "LegalHoldReason",
                table: "users");
        }
    }
}
