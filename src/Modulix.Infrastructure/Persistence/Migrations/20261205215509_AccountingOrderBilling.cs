using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountingOrderBilling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceOrderId",
                schema: "accounting",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceOrderNumber",
                schema: "accounting",
                table: "Invoices",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceOrderLineId",
                schema: "accounting",
                table: "InvoiceLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderLineBillings",
                schema: "accounting",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BilledQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLineBillings", x => x.Id);
                    table.CheckConstraint("CK_OrderLineBillings_Quantity", "[BilledQuantity] >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_SourceOrder",
                schema: "accounting",
                table: "Invoices",
                columns: new[] { "TenantId", "SourceOrderId" },
                filter: "[SourceOrderId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderLineBillings_Order",
                schema: "accounting",
                table: "OrderLineBillings",
                columns: new[] { "TenantId", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "UX_OrderLineBillings_Line",
                schema: "accounting",
                table: "OrderLineBillings",
                columns: new[] { "TenantId", "OrderLineId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "accounting", "OrderLineBillings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "accounting", "OrderLineBillings");
            migrationBuilder.DropTable(
                name: "OrderLineBillings",
                schema: "accounting");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_SourceOrder",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SourceOrderId",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SourceOrderNumber",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SourceOrderLineId",
                schema: "accounting",
                table: "InvoiceLines");
        }
    }
}
