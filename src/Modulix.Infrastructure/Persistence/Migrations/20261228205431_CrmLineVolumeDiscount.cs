using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmLineVolumeDiscount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PriceOverridden",
                schema: "crm",
                table: "QuoteLines",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscount",
                schema: "crm",
                table: "QuoteLines",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "VolumeDiscountListId",
                schema: "crm",
                table: "QuoteLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VolumeDiscountListName",
                schema: "crm",
                table: "QuoteLines",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscountPercent",
                schema: "crm",
                table: "QuoteLines",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscountUnitAmount",
                schema: "crm",
                table: "QuoteLines",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "PriceOverridden",
                schema: "crm",
                table: "OpportunityLines",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscount",
                schema: "crm",
                table: "OpportunityLines",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "VolumeDiscountListId",
                schema: "crm",
                table: "OpportunityLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VolumeDiscountListName",
                schema: "crm",
                table: "OpportunityLines",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscountPercent",
                schema: "crm",
                table: "OpportunityLines",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeDiscountUnitAmount",
                schema: "crm",
                table: "OpportunityLines",
                type: "decimal(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PriceOverridden",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscount",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountListId",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountListName",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountPercent",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountUnitAmount",
                schema: "crm",
                table: "QuoteLines");

            migrationBuilder.DropColumn(
                name: "PriceOverridden",
                schema: "crm",
                table: "OpportunityLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscount",
                schema: "crm",
                table: "OpportunityLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountListId",
                schema: "crm",
                table: "OpportunityLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountListName",
                schema: "crm",
                table: "OpportunityLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountPercent",
                schema: "crm",
                table: "OpportunityLines");

            migrationBuilder.DropColumn(
                name: "VolumeDiscountUnitAmount",
                schema: "crm",
                table: "OpportunityLines");
        }
    }
}
