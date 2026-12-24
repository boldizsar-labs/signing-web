using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DirectSigner.Web.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionTsaProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TsaProfile",
                table: "SigningSessions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TsaProfile",
                table: "SigningSessions");
        }
    }
}
