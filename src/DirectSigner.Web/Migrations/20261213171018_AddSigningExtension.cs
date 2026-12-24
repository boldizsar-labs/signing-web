using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DirectSigner.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddSigningExtension : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Operation",
                table: "SigningSessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Operation",
                table: "SigningSessions");
        }
    }
}
