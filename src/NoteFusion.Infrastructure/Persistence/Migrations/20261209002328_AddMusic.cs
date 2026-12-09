using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMusic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "groove_bars",
                table: "transcriptions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "groove_bpm",
                table: "transcriptions",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "groove_feel",
                table: "transcriptions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "groove_key",
                table: "transcriptions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MusicSongId",
                table: "transcription_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "music_grooves",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TranscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DeviceFingerprint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Feel = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    FeelText = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Bpm = table.Column<int>(type: "integer", nullable: false),
                    Meter = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    AudioKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Bars = table.Column<int>(type: "integer", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ClaimedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_music_grooves", x => x.Id);
                    table.ForeignKey(
                        name: "FK_music_grooves_transcriptions_TranscriptionId",
                        column: x => x.TranscriptionId,
                        principalTable: "transcriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_music_grooves_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "music_songs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DeviceFingerprint = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RequestJson = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PlanJson = table.Column<string>(type: "text", nullable: true),
                    AudioKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    WordsJson = table.Column<string>(type: "text", nullable: true),
                    ProviderSongId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    JobId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SavedId = table.Column<Guid>(type: "uuid", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ClaimedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_music_songs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_music_songs_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_music_grooves_DeviceFingerprint",
                table: "music_grooves",
                column: "DeviceFingerprint");

            migrationBuilder.CreateIndex(
                name: "IX_music_grooves_Status_CreatedAtUtc",
                table: "music_grooves",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_music_grooves_TranscriptionId",
                table: "music_grooves",
                column: "TranscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_music_grooves_UserId_CreatedAtUtc",
                table: "music_grooves",
                columns: new[] { "UserId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_music_songs_DeviceFingerprint",
                table: "music_songs",
                column: "DeviceFingerprint");

            migrationBuilder.CreateIndex(
                name: "IX_music_songs_Status_CreatedAtUtc",
                table: "music_songs",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_music_songs_UserId_CreatedAtUtc",
                table: "music_songs",
                columns: new[] { "UserId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "music_grooves");

            migrationBuilder.DropTable(
                name: "music_songs");

            migrationBuilder.DropColumn(
                name: "groove_bars",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "groove_bpm",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "groove_feel",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "groove_key",
                table: "transcriptions");

            migrationBuilder.DropColumn(
                name: "MusicSongId",
                table: "transcription_jobs");
        }
    }
}
