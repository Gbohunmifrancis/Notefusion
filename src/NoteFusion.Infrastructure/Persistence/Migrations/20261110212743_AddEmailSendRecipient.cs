using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailSendRecipient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecipientHash",
                table: "email_sends",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_email_sends_RecipientHash_SentAtUtc",
                table: "email_sends",
                columns: new[] { "RecipientHash", "SentAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_email_sends_RecipientHash_SentAtUtc",
                table: "email_sends");

            migrationBuilder.DropColumn(
                name: "RecipientHash",
                table: "email_sends");
        }
    }
}
