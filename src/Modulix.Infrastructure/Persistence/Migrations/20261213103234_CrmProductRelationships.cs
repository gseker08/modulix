using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmProductRelationships : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsOptional",
                schema: "crm",
                table: "ProductComponents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ProductRelationships",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RelatedProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: false),
                    Direction = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    ValidTo = table.Column<DateOnly>(type: "date", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductRelationships", x => x.Id);
                    table.UniqueConstraint("AK_ProductRelationships_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_ProductRelationships_Direction", "[Direction] IN ('OneWay','TwoWay')");
                    table.CheckConstraint("CK_ProductRelationships_Self", "[ProductId] <> [RelatedProductId]");
                    table.CheckConstraint("CK_ProductRelationships_Type", "[Type] IN ('UpSell','CrossSell','Accessory','Substitute')");
                    table.ForeignKey(
                        name: "FK_ProductRelationships_Products_TenantId_ProductId",
                        columns: x => new { x.TenantId, x.ProductId },
                        principalSchema: "crm",
                        principalTable: "Products",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductRelationships_Products_TenantId_RelatedProductId",
                        columns: x => new { x.TenantId, x.RelatedProductId },
                        principalSchema: "crm",
                        principalTable: "Products",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductRelationships_TenantId_RelatedProductId",
                schema: "crm",
                table: "ProductRelationships",
                columns: new[] { "TenantId", "RelatedProductId" });

            migrationBuilder.CreateIndex(
                name: "UX_ProductRelationships_Pair",
                schema: "crm",
                table: "ProductRelationships",
                columns: new[] { "TenantId", "ProductId", "RelatedProductId", "Type" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "ProductRelationships");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "ProductRelationships");

            migrationBuilder.DropTable(
                name: "ProductRelationships",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "IsOptional",
                schema: "crm",
                table: "ProductComponents");
        }
    }
}
