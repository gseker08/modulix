using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTeamBusinessUnit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BusinessUnitId",
                schema: "core",
                table: "Teams",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_Teams_BusinessUnit",
                schema: "core",
                table: "Teams",
                columns: new[] { "TenantId", "BusinessUnitId" },
                unique: true,
                filter: "[BusinessUnitId] IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Teams_BusinessUnits_TenantId_BusinessUnitId",
                schema: "core",
                table: "Teams",
                columns: new[] { "TenantId", "BusinessUnitId" },
                principalSchema: "core",
                principalTable: "BusinessUnits",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Teams_BusinessUnits_TenantId_BusinessUnitId",
                schema: "core",
                table: "Teams");

            migrationBuilder.DropIndex(
                name: "UX_Teams_BusinessUnit",
                schema: "core",
                table: "Teams");

            migrationBuilder.DropColumn(
                name: "BusinessUnitId",
                schema: "core",
                table: "Teams");
        }
    }
}
