using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSupportChatPicturesAndPresence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PictureHeight",
                table: "support_messages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PictureKey",
                table: "support_messages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PictureWidth",
                table: "support_messages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CustomerSeenAtUtc",
                table: "support_conversations",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PictureHeight",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "PictureKey",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "PictureWidth",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "CustomerSeenAtUtc",
                table: "support_conversations");
        }
    }
}
