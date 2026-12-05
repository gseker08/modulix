using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountingReturnInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Invoices_SupplierDocument",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalInvoiceId",
                schema: "accounting",
                table: "Invoices",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReturnedAmount",
                schema: "accounting",
                table: "Invoices",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "OriginalLineId",
                schema: "accounting",
                table: "InvoiceLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Original",
                schema: "accounting",
                table: "Invoices",
                columns: new[] { "TenantId", "OriginalInvoiceId" },
                filter: "[OriginalInvoiceId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Invoices_SupplierDocument",
                schema: "accounting",
                table: "Invoices",
                columns: new[] { "TenantId", "AccountId", "Kind", "SupplierDocumentNo" },
                unique: true,
                filter: "[SupplierDocumentNo] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Invoices_Invoices_TenantId_OriginalInvoiceId",
                schema: "accounting",
                table: "Invoices",
                columns: new[] { "TenantId", "OriginalInvoiceId" },
                principalSchema: "accounting",
                principalTable: "Invoices",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Invoices_Invoices_TenantId_OriginalInvoiceId",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_Original",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "UX_Invoices_SupplierDocument",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "OriginalInvoiceId",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "ReturnedAmount",
                schema: "accounting",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "OriginalLineId",
                schema: "accounting",
                table: "InvoiceLines");

            migrationBuilder.CreateIndex(
                name: "UX_Invoices_SupplierDocument",
                schema: "accounting",
                table: "Invoices",
                columns: new[] { "TenantId", "AccountId", "SupplierDocumentNo" },
                unique: true,
                filter: "[SupplierDocumentNo] IS NOT NULL");
        }
    }
}
