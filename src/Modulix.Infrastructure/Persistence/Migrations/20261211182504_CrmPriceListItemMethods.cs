using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmPriceListItemMethods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ListPrice",
                schema: "crm",
                table: "Products",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ListPriceCurrency",
                schema: "crm",
                table: "Products",
                type: "char(3)",
                unicode: false,
                fixedLength: true,
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StandardCost",
                schema: "crm",
                table: "Products",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Percent",
                schema: "crm",
                table: "PriceListItems",
                type: "decimal(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingMethod",
                schema: "crm",
                table: "PriceListItems",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Amount");

            migrationBuilder.AddColumn<string>(
                name: "QuantitySelling",
                schema: "crm",
                table: "PriceListItems",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "NoControl");

            migrationBuilder.AddColumn<decimal>(
                name: "RoundingAmount",
                schema: "crm",
                table: "PriceListItems",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RoundingOption",
                schema: "crm",
                table: "PriceListItems",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RoundingPolicy",
                schema: "crm",
                table: "PriceListItems",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<Guid>(
                name: "UnitId",
                schema: "crm",
                table: "PriceListItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PriceListItems_TenantId_UnitId",
                schema: "crm",
                table: "PriceListItems",
                columns: new[] { "TenantId", "UnitId" });

            migrationBuilder.AddForeignKey(
                name: "FK_PriceListItems_MeasureUnits_TenantId_UnitId",
                schema: "crm",
                table: "PriceListItems",
                columns: new[] { "TenantId", "UnitId" },
                principalSchema: "crm",
                principalTable: "MeasureUnits",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PriceListItems_MeasureUnits_TenantId_UnitId",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropIndex(
                name: "IX_PriceListItems_TenantId_UnitId",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "ListPrice",
                schema: "crm",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "ListPriceCurrency",
                schema: "crm",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "StandardCost",
                schema: "crm",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "Percent",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "PricingMethod",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "QuantitySelling",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "RoundingAmount",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "RoundingOption",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "RoundingPolicy",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "UnitId",
                schema: "crm",
                table: "PriceListItems");
        }
    }
}
