using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWhatsAppLinkConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PendingLinkCodeHash",
                table: "whatsapp_contacts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PendingLinkExpiresAtUtc",
                table: "whatsapp_contacts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PendingLinkUserId",
                table: "whatsapp_contacts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_messages_IsPreview_CreatedAtUtc",
                table: "whatsapp_messages",
                columns: new[] { "IsPreview", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_contacts_PendingLinkUserId",
                table: "whatsapp_contacts",
                column: "PendingLinkUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_whatsapp_contacts_users_PendingLinkUserId",
                table: "whatsapp_contacts",
                column: "PendingLinkUserId",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_whatsapp_contacts_users_PendingLinkUserId",
                table: "whatsapp_contacts");

            migrationBuilder.DropIndex(
                name: "IX_whatsapp_messages_IsPreview_CreatedAtUtc",
                table: "whatsapp_messages");

            migrationBuilder.DropIndex(
                name: "IX_whatsapp_contacts_PendingLinkUserId",
                table: "whatsapp_contacts");

            migrationBuilder.DropColumn(
                name: "PendingLinkCodeHash",
                table: "whatsapp_contacts");

            migrationBuilder.DropColumn(
                name: "PendingLinkExpiresAtUtc",
                table: "whatsapp_contacts");

            migrationBuilder.DropColumn(
                name: "PendingLinkUserId",
                table: "whatsapp_contacts");
        }
    }
}
