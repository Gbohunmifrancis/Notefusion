using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Who a saved sheet's song is by, as its PDF credits them ("By …"): a linked song's artist or an upload's own tag,
    /// filled when the job is filed, else what the owner types when they download the PDF. Null for every sheet before.
    /// </summary>
    public partial class AddSheetArtist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "artist",
                table: "transcriptions",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "artist",
                table: "transcriptions");
        }
    }
}
