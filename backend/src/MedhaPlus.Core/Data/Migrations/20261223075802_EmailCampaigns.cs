using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MedhaPlus.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class EmailCampaigns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MailBatch",
                table: "OutboundMessages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MailField",
                table: "OutboundMessages",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Subject",
                table: "Campaigns",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MailBatch",
                table: "OutboundMessages");

            migrationBuilder.DropColumn(
                name: "MailField",
                table: "OutboundMessages");

            migrationBuilder.DropColumn(
                name: "Subject",
                table: "Campaigns");
        }
    }
}
