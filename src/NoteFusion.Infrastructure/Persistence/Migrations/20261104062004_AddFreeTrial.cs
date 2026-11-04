using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFreeTrial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Unlocked",
                table: "transcriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsTrial",
                table: "transcription_jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LowAccuracyWaivedAtUtc",
                table: "transcription_jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrialAddress",
                table: "transcription_jobs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transcription_jobs_TrialAddress",
                table: "transcription_jobs",
                column: "TrialAddress",
                filter: "\"TrialAddress\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transcription_jobs_TrialAddress",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "Unlocked",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "IsTrial",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "LowAccuracyWaivedAtUtc",
                table: "transcription_jobs");

            migrationBuilder.DropColumn(
                name: "TrialAddress",
                table: "transcription_jobs");
        }
    }
}
