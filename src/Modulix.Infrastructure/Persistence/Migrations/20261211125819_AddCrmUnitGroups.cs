using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmUnitGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsBase",
                schema: "crm",
                table: "MeasureUnits",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ParentUnitId",
                schema: "crm",
                table: "MeasureUnits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Quantity",
                schema: "crm",
                table: "MeasureUnits",
                type: "decimal(28,10)",
                precision: 28,
                scale: 10,
                nullable: false,
                defaultValue: 1m);

            migrationBuilder.AddColumn<Guid>(
                name: "UnitGroupId",
                schema: "crm",
                table: "MeasureUnits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "UnitGroups",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitGroups", x => x.Id);
                    table.UniqueConstraint("AK_UnitGroups_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_MeasureUnits_TenantId_ParentUnitId",
                schema: "crm",
                table: "MeasureUnits",
                columns: new[] { "TenantId", "ParentUnitId" });

            migrationBuilder.CreateIndex(
                name: "UX_MeasureUnits_OneBase",
                schema: "crm",
                table: "MeasureUnits",
                columns: new[] { "TenantId", "UnitGroupId" },
                unique: true,
                filter: "[IsBase] = 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MeasureUnits_Base",
                schema: "crm",
                table: "MeasureUnits",
                sql: "[IsBase] = 0 OR ([ParentUnitId] IS NULL AND [FactorToBase] = 1)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MeasureUnits_Quantity",
                schema: "crm",
                table: "MeasureUnits",
                sql: "[Quantity] > 0");

            migrationBuilder.CreateIndex(
                name: "UX_UnitGroups_Key",
                schema: "crm",
                table: "UnitGroups",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_UnitGroups_Name",
                schema: "crm",
                table: "UnitGroups",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_MeasureUnits_MeasureUnits_TenantId_ParentUnitId",
                schema: "crm",
                table: "MeasureUnits",
                columns: new[] { "TenantId", "ParentUnitId" },
                principalSchema: "crm",
                principalTable: "MeasureUnits",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MeasureUnits_UnitGroups_TenantId_UnitGroupId",
                schema: "crm",
                table: "MeasureUnits",
                columns: new[] { "TenantId", "UnitGroupId" },
                principalSchema: "crm",
                principalTable: "UnitGroups",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "UnitGroups");

            // Veri taşıma (yalnız ekleme, tekrar çalıştırmak güvenli): eski altı sabit GroupKey'den tenant başına grup, temel birim ve üst birim bağları.
            // FactorToBase ve GroupKey değişmez; önceki sürüm koduyla geriye uyum korunur.
            migrationBuilder.Sql(UnitGroupBackfillSql.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "UnitGroups");

            migrationBuilder.DropForeignKey(
                name: "FK_MeasureUnits_MeasureUnits_TenantId_ParentUnitId",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropForeignKey(
                name: "FK_MeasureUnits_UnitGroups_TenantId_UnitGroupId",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropTable(
                name: "UnitGroups",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_MeasureUnits_TenantId_ParentUnitId",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropIndex(
                name: "UX_MeasureUnits_OneBase",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MeasureUnits_Base",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MeasureUnits_Quantity",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropColumn(
                name: "IsBase",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropColumn(
                name: "ParentUnitId",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropColumn(
                name: "Quantity",
                schema: "crm",
                table: "MeasureUnits");

            migrationBuilder.DropColumn(
                name: "UnitGroupId",
                schema: "crm",
                table: "MeasureUnits");
        }
    }
}
