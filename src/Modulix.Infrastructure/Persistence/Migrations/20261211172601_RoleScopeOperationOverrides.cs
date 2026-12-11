using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RoleScopeOperationOverrides : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RoleScopeOperationOverrides",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Operation = table.Column<int>(type: "int", nullable: false),
                    Scope = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleScopeOperationOverrides", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RoleScopeOperationOverrides_Roles_TenantId_RoleId",
                        columns: x => new { x.TenantId, x.RoleId },
                        principalSchema: "core",
                        principalTable: "Roles",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RoleScopeOperationOverrides_TenantId_RoleId_EntityKey_Operation",
                schema: "core",
                table: "RoleScopeOperationOverrides",
                columns: new[] { "TenantId", "RoleId", "EntityKey", "Operation" },
                unique: true);

            // Yeni tenant tablosu Row-Level Security politikasına girer (ADR-0002/0020, ikinci katman). Tablo boş eklenir;
            // hücre yoksa kapsam hesabı bugünküyle aynıdır.
            TenantIsolationSql.AddTable(migrationBuilder, "core", "RoleScopeOperationOverrides");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "RoleScopeOperationOverrides");

            migrationBuilder.DropTable(
                name: "RoleScopeOperationOverrides",
                schema: "core");
        }
    }
}
