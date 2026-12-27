using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WarehouseMovementOrderLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DeliveryId",
                schema: "warehouse",
                table: "StockMovements",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrderId",
                schema: "warehouse",
                table: "StockMovements",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrderLineId",
                schema: "warehouse",
                table: "StockMovements",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_TenantId_DeliveryId",
                schema: "warehouse",
                table: "StockMovements",
                columns: new[] { "TenantId", "DeliveryId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_TenantId_OrderId",
                schema: "warehouse",
                table: "StockMovements",
                columns: new[] { "TenantId", "OrderId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockMovements_OrderLink",
                schema: "warehouse",
                table: "StockMovements",
                sql: "([OrderId] IS NULL AND [DeliveryId] IS NULL AND [OrderLineId] IS NULL) OR ([OrderId] IS NOT NULL AND [DeliveryId] IS NOT NULL AND [OrderLineId] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockMovements_TenantId_DeliveryId",
                schema: "warehouse",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_TenantId_OrderId",
                schema: "warehouse",
                table: "StockMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockMovements_OrderLink",
                schema: "warehouse",
                table: "StockMovements");

            migrationBuilder.DropColumn(
                name: "DeliveryId",
                schema: "warehouse",
                table: "StockMovements");

            migrationBuilder.DropColumn(
                name: "OrderId",
                schema: "warehouse",
                table: "StockMovements");

            migrationBuilder.DropColumn(
                name: "OrderLineId",
                schema: "warehouse",
                table: "StockMovements");
        }
    }
}
