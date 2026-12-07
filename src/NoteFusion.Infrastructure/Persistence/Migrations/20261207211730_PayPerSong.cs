using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayPerSong : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Access",
                table: "transcriptions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "FreePartJson",
                table: "transcriptions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Access",
                table: "transcription_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreditUnlockedAtUtc",
                table: "transcription_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FreePartJson",
                table: "transcription_jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ClaimedJobId",
                table: "preview_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FreePartJson",
                table: "preview_jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResultJson",
                table: "preview_jobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Songs",
                table: "plans",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "UnlockJobId",
                table: "payment_transactions",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Access",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "FreePartJson",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "Access",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "CreditUnlockedAtUtc",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "FreePartJson",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "ClaimedJobId",
                table: "preview_jobs");

            migrationBuilder.DropColumn(
                name: "FreePartJson",
                table: "preview_jobs");

            migrationBuilder.DropColumn(
                name: "ResultJson",
                table: "preview_jobs");

            migrationBuilder.DropColumn(
                name: "Songs",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "UnlockJobId",
                table: "payment_transactions");
        }
    }
}
