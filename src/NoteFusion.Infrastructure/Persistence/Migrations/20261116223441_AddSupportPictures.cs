using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSupportPictures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PictureHeight",
                table: "support_messages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PictureWidth",
                table: "support_messages",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "support_pictures",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Jpeg = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_support_pictures", x => x.Id);
                    table.ForeignKey(
                        name: "FK_support_pictures_support_messages_Id",
                        column: x => x.Id,
                        principalTable: "support_messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_support_pictures_CreatedAtUtc",
                table: "support_pictures",
                column: "CreatedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "support_pictures");

            migrationBuilder.DropColumn(
                name: "PictureHeight",
                table: "support_messages");

            migrationBuilder.DropColumn(
                name: "PictureWidth",
                table: "support_messages");
        }
    }
}
