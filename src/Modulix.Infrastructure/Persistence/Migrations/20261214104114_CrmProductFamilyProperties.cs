using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmProductFamilyProperties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductFamilyProperties",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FamilyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    DataType = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    DefaultValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsRequired = table.Column<bool>(type: "bit", nullable: false),
                    IsHidden = table.Column<bool>(type: "bit", nullable: false),
                    MinValue = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    MaxValue = table.Column<decimal>(type: "decimal(18,4)", precision: 18, scale: 4, nullable: true),
                    MaxLength = table.Column<int>(type: "int", nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductFamilyProperties", x => x.Id);
                    table.UniqueConstraint("AK_ProductFamilyProperties_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_ProductFamilyProperties_DataType", "[DataType] IN ('Choice','Text','Integer','Decimal','YesNo')");
                    table.ForeignKey(
                        name: "FK_ProductFamilyProperties_ProductCategories_TenantId_FamilyId",
                        columns: x => new { x.TenantId, x.FamilyId },
                        principalSchema: "crm",
                        principalTable: "ProductCategories",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductFamilyPropertyOptions",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    Label = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductFamilyPropertyOptions", x => x.Id);
                    table.UniqueConstraint("AK_ProductFamilyPropertyOptions_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_ProductFamilyPropertyOptions_ProductFamilyProperties_TenantId_PropertyId",
                        columns: x => new { x.TenantId, x.PropertyId },
                        principalSchema: "crm",
                        principalTable: "ProductFamilyProperties",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductFamilyPropertyOverrides",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FamilyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PropertyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DefaultValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    IsRequired = table.Column<bool>(type: "bit", nullable: true),
                    IsHidden = table.Column<bool>(type: "bit", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductFamilyPropertyOverrides", x => x.Id);
                    table.UniqueConstraint("AK_ProductFamilyPropertyOverrides_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_ProductFamilyPropertyOverrides_ProductCategories_TenantId_FamilyId",
                        columns: x => new { x.TenantId, x.FamilyId },
                        principalSchema: "crm",
                        principalTable: "ProductCategories",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductFamilyPropertyOverrides_ProductFamilyProperties_TenantId_PropertyId",
                        columns: x => new { x.TenantId, x.PropertyId },
                        principalSchema: "crm",
                        principalTable: "ProductFamilyProperties",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_ProductFamilyProperties_Key",
                schema: "crm",
                table: "ProductFamilyProperties",
                columns: new[] { "TenantId", "FamilyId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ProductFamilyPropertyOptions_Key",
                schema: "crm",
                table: "ProductFamilyPropertyOptions",
                columns: new[] { "TenantId", "PropertyId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductFamilyPropertyOverrides_TenantId_PropertyId",
                schema: "crm",
                table: "ProductFamilyPropertyOverrides",
                columns: new[] { "TenantId", "PropertyId" });

            migrationBuilder.CreateIndex(
                name: "UX_ProductFamilyPropertyOverrides_Pair",
                schema: "crm",
                table: "ProductFamilyPropertyOverrides",
                columns: new[] { "TenantId", "FamilyId", "PropertyId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "ProductFamilyProperties");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "ProductFamilyPropertyOptions");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "ProductFamilyPropertyOverrides");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "ProductFamilyPropertyOverrides");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "ProductFamilyPropertyOptions");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "ProductFamilyProperties");

            migrationBuilder.DropTable(
                name: "ProductFamilyPropertyOptions",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "ProductFamilyPropertyOverrides",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "ProductFamilyProperties",
                schema: "crm");
        }
    }
}
