using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WarehouseRecordOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                schema: "warehouse",
                table: "CustomsDeclarations",
                type: "uniqueidentifier",
                nullable: true);

            // Mevcut beyannamelerin sorumlusu oluşturan kullanıcıdır (RLS altında tenant tenant; bilinmeyen boş kalır).
            migrationBuilder.Sql(WarehouseOwnerBackfillSql.AllTenants);

            migrationBuilder.CreateIndex(
                name: "IX_CustomsDeclarations_Owner",
                schema: "warehouse",
                table: "CustomsDeclarations",
                columns: new[] { "TenantId", "OwnerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CustomsDeclarations_Owner",
                schema: "warehouse",
                table: "CustomsDeclarations");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "warehouse",
                table: "CustomsDeclarations");
        }
    }
}
