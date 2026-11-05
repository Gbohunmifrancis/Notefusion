using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedbackAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AssistantCheckedAtUtc",
                table: "user_feedback",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AssistantNeedsYou",
                table: "user_feedback",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "AssistantRepliedAtUtc",
                table: "user_feedback",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssistantWhy",
                table: "user_feedback",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_feedback_AssistantCheckedAtUtc_CreatedAtUtc",
                table: "user_feedback",
                columns: new[] { "AssistantCheckedAtUtc", "CreatedAtUtc" });

            // Feedback from before the assistant is marked looked at, at its own time: only what comes in from now on is
            // answered automatically (what is already there was, or will be, answered by a person).
            migrationBuilder.Sql("UPDATE user_feedback SET \"AssistantCheckedAtUtc\" = \"CreatedAtUtc\" WHERE \"AssistantCheckedAtUtc\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_user_feedback_AssistantCheckedAtUtc_CreatedAtUtc",
                table: "user_feedback");

            migrationBuilder.DropColumn(
                name: "AssistantCheckedAtUtc",
                table: "user_feedback");

            migrationBuilder.DropColumn(
                name: "AssistantNeedsYou",
                table: "user_feedback");

            migrationBuilder.DropColumn(
                name: "AssistantRepliedAtUtc",
                table: "user_feedback");

            migrationBuilder.DropColumn(
                name: "AssistantWhy",
                table: "user_feedback");
        }
    }
}
