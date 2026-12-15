using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class GmailImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GmailKeywords",
                table: "Organizations",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GoogleAccountEmail",
                table: "Organizations",
                type: "TEXT",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GoogleClientSecretsProtected",
                table: "Organizations",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GoogleTokenProtected",
                table: "Organizations",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GmailKeywords",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "GoogleAccountEmail",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "GoogleClientSecretsProtected",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "GoogleTokenProtected",
                table: "Organizations");
        }
    }
}
