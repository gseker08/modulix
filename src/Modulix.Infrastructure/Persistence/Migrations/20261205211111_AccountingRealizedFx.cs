using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountingRealizedFx : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ExchangeRate",
                schema: "accounting",
                table: "Payments",
                type: "decimal(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExchangeRateDate",
                schema: "accounting",
                table: "Payments",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FxDifferenceLocal",
                schema: "accounting",
                table: "PaymentAllocations",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "InvoiceExchangeRate",
                schema: "accounting",
                table: "PaymentAllocations",
                type: "decimal(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExchangeRate",
                schema: "accounting",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ExchangeRateDate",
                schema: "accounting",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "FxDifferenceLocal",
                schema: "accounting",
                table: "PaymentAllocations");

            migrationBuilder.DropColumn(
                name: "InvoiceExchangeRate",
                schema: "accounting",
                table: "PaymentAllocations");
        }
    }
}
