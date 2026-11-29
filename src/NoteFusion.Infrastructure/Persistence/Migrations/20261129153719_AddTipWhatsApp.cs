using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// <c>device_tokens.TipWhatsApp</c>: the phone's app code opens the WhatsApp tip (its card and its notification's
    /// tap open the chat). False for every phone until its code says so at its next registration.
    /// </summary>
    public partial class AddTipWhatsApp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "TipWhatsApp",
                table: "device_tokens",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TipWhatsApp",
                table: "device_tokens");
        }
    }
}
