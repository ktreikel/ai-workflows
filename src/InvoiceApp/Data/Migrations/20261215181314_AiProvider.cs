using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiProvider : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiBaseUrl",
                table: "Organizations",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiModel",
                table: "Organizations",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiProvider",
                table: "Organizations",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Claude");   // olemasolevad ettevõtted jätkavad Claude'iga

            migrationBuilder.AddColumn<string>(
                name: "OpenAiApiKeyHint",
                table: "Organizations",
                type: "TEXT",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OpenAiApiKeyProtected",
                table: "Organizations",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiBaseUrl",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "AiModel",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "AiProvider",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "OpenAiApiKeyHint",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "OpenAiApiKeyProtected",
                table: "Organizations");
        }
    }
}
