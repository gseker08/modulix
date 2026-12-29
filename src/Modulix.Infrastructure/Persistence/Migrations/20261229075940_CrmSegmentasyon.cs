using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmSegmentasyon : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SegmentField",
                schema: "crm",
                table: "PriceLists",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerClass",
                schema: "crm",
                table: "Companies",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SegmentationPolicies",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PricingField = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClassMethod = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PeriodMonths = table.Column<int>(type: "int", nullable: false),
                    UnclassifiedMode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ClassesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastRunSkippedCount = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SegmentationPolicies", x => x.Id);
                    table.UniqueConstraint("AK_SegmentationPolicies_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_SegmentationPolicies_TenantId",
                schema: "crm",
                table: "SegmentationPolicies",
                column: "TenantId",
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SegmentationPolicies");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SegmentationPolicies");

            migrationBuilder.DropTable(
                name: "SegmentationPolicies",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "SegmentField",
                schema: "crm",
                table: "PriceLists");

            migrationBuilder.DropColumn(
                name: "CustomerClass",
                schema: "crm",
                table: "Companies");
        }
    }
}
