using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmOpportunityLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AmountSource",
                schema: "crm",
                table: "Opportunities",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Manual");

            migrationBuilder.AddColumn<Guid>(
                name: "PriceListId",
                schema: "crm",
                table: "Opportunities",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OpportunityLines",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OpportunityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProductCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UnitName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Quantity = table.Column<decimal>(type: "decimal(28,10)", precision: 28, scale: 10, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(28,10)", precision: 28, scale: 10, nullable: false),
                    DiscountKind = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    DiscountValue = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    LineTotal = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpportunityLines", x => x.Id);
                    table.UniqueConstraint("AK_OpportunityLines_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_OpportunityLines_Amounts", "[Quantity] > 0 AND [UnitPrice] >= 0 AND [DiscountValue] >= 0");
                    table.ForeignKey(
                        name: "FK_OpportunityLines_Opportunities_TenantId_OpportunityId",
                        columns: x => new { x.TenantId, x.OpportunityId },
                        principalSchema: "crm",
                        principalTable: "Opportunities",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OpportunityLines_Products_TenantId_ProductId",
                        columns: x => new { x.TenantId, x.ProductId },
                        principalSchema: "crm",
                        principalTable: "Products",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Opportunities_TenantId_PriceListId",
                schema: "crm",
                table: "Opportunities",
                columns: new[] { "TenantId", "PriceListId" });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityLines_TenantId_OpportunityId_Position",
                schema: "crm",
                table: "OpportunityLines",
                columns: new[] { "TenantId", "OpportunityId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityLines_TenantId_ProductId",
                schema: "crm",
                table: "OpportunityLines",
                columns: new[] { "TenantId", "ProductId" });

            migrationBuilder.AddForeignKey(
                name: "FK_Opportunities_PriceLists_TenantId_PriceListId",
                schema: "crm",
                table: "Opportunities",
                columns: new[] { "TenantId", "PriceListId" },
                principalSchema: "crm",
                principalTable: "PriceLists",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            // Yeni tenant tablosu satır düzeyi güvenlik politikasına eklenir.
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "OpportunityLines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "OpportunityLines");

            migrationBuilder.DropForeignKey(
                name: "FK_Opportunities_PriceLists_TenantId_PriceListId",
                schema: "crm",
                table: "Opportunities");

            migrationBuilder.DropTable(
                name: "OpportunityLines",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_Opportunities_TenantId_PriceListId",
                schema: "crm",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "AmountSource",
                schema: "crm",
                table: "Opportunities");

            migrationBuilder.DropColumn(
                name: "PriceListId",
                schema: "crm",
                table: "Opportunities");
        }
    }
}
