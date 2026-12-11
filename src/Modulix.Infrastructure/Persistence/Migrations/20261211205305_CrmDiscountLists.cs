using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmDiscountLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DiscountListId",
                schema: "crm",
                table: "PriceListItems",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DiscountLists",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Currency = table.Column<string>(type: "char(3)", unicode: false, fixedLength: true, maxLength: 3, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscountLists", x => x.Id);
                    table.UniqueConstraint("AK_DiscountLists_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DiscountLists_Kind", "([Kind] = 'Percent' AND [Currency] IS NULL) OR ([Kind] = 'Amount' AND [Currency] IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "DiscountListRanges",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DiscountListId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BeginQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    EndQuantity = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    Value = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscountListRanges", x => x.Id);
                    table.UniqueConstraint("AK_DiscountListRanges_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DiscountListRanges_Range", "[BeginQuantity] > 0 AND ([EndQuantity] IS NULL OR [EndQuantity] >= [BeginQuantity]) AND [Value] > 0");
                    table.ForeignKey(
                        name: "FK_DiscountListRanges_DiscountLists_TenantId_DiscountListId",
                        columns: x => new { x.TenantId, x.DiscountListId },
                        principalSchema: "crm",
                        principalTable: "DiscountLists",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PriceListItems_TenantId_DiscountListId",
                schema: "crm",
                table: "PriceListItems",
                columns: new[] { "TenantId", "DiscountListId" });

            migrationBuilder.CreateIndex(
                name: "UX_DiscountListRanges_Begin",
                schema: "crm",
                table: "DiscountListRanges",
                columns: new[] { "TenantId", "DiscountListId", "BeginQuantity" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_DiscountLists_Name",
                schema: "crm",
                table: "DiscountLists",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PriceListItems_DiscountLists_TenantId_DiscountListId",
                schema: "crm",
                table: "PriceListItems",
                columns: new[] { "TenantId", "DiscountListId" },
                principalSchema: "crm",
                principalTable: "DiscountLists",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DiscountLists");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DiscountListRanges");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DiscountListRanges");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DiscountLists");

            migrationBuilder.DropForeignKey(
                name: "FK_PriceListItems_DiscountLists_TenantId_DiscountListId",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropTable(
                name: "DiscountListRanges",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "DiscountLists",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_PriceListItems_TenantId_DiscountListId",
                schema: "crm",
                table: "PriceListItems");

            migrationBuilder.DropColumn(
                name: "DiscountListId",
                schema: "crm",
                table: "PriceListItems");
        }
    }
}
