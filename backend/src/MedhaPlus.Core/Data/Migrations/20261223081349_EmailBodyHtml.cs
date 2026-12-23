using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedhaPlus.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailBodyHtml : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BodyHtml",
                table: "Campaigns",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BodyHtml",
                table: "Campaigns");
        }
    }
}
