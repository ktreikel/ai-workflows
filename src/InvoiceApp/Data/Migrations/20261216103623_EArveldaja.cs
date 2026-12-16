using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InvoiceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class EArveldaja : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EArveldajaConnectedAs",
                table: "Organizations",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EArveldajaDemo",
                table: "Organizations",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "EArveldajaKeyProtected",
                table: "Organizations",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EArveldajaKindAccountsJson",
                table: "Organizations",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EArveldajaError",
                table: "Documents",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EArveldajaId",
                table: "Documents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EArveldajaError",
                table: "BankTransactions",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EArveldajaId",
                table: "BankTransactions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SupplierCosts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SupplierKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SupplierName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PurchaseArticleId = table.Column<int>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    ReverseChargeGoods = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierCosts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupplierCosts_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierCosts_OrganizationId_SupplierKey",
                table: "SupplierCosts",
                columns: new[] { "OrganizationId", "SupplierKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupplierCosts");

            migrationBuilder.DropColumn(
                name: "EArveldajaConnectedAs",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "EArveldajaDemo",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "EArveldajaKeyProtected",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "EArveldajaKindAccountsJson",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "EArveldajaError",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "EArveldajaId",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "EArveldajaError",
                table: "BankTransactions");

            migrationBuilder.DropColumn(
                name: "EArveldajaId",
                table: "BankTransactions");
        }
    }
}
