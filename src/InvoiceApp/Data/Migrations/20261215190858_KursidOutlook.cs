using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class KursidOutlook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountantEmail",
                table: "Organizations",
                type: "TEXT",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MicrosoftAccountEmail",
                table: "Organizations",
                type: "TEXT",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MicrosoftClientId",
                table: "Organizations",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MicrosoftTokenProtected",
                table: "Organizations",
                type: "TEXT",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EurRate",
                table: "Documents",
                type: "TEXT",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EurRateDate",
                table: "Documents",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExchangeRates",
                columns: table => new
                {
                    Currency = table.Column<string>(type: "TEXT", maxLength: 3, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Rate = table.Column<decimal>(type: "TEXT", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeRates", x => new { x.Currency, x.Date });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExchangeRates");

            migrationBuilder.DropColumn(
                name: "AccountantEmail",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "MicrosoftAccountEmail",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "MicrosoftClientId",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "MicrosoftTokenProtected",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "EurRate",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "EurRateDate",
                table: "Documents");
        }
    }
}
