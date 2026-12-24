using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DirectSigner.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddSigningClause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClauseFileName",
                table: "SigningSessions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClauseMode",
                table: "SigningSessions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClauseText",
                table: "SigningSessions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClauseFileName",
                table: "SigningSessions");

            migrationBuilder.DropColumn(
                name: "ClauseMode",
                table: "SigningSessions");

            migrationBuilder.DropColumn(
                name: "ClauseText",
                table: "SigningSessions");
        }
    }
}
