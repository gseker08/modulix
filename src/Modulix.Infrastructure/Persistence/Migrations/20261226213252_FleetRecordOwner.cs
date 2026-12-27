using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FleetRecordOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                schema: "fleet",
                table: "Vehicles",
                type: "uniqueidentifier",
                nullable: true);

            // Mevcut araçların sorumlusu oluşturan kullanıcıdır (RLS altında tenant tenant; bilinmeyen boş kalır).
            migrationBuilder.Sql(FleetOwnerBackfillSql.AllTenants);

            migrationBuilder.CreateIndex(
                name: "IX_Vehicles_Owner",
                schema: "fleet",
                table: "Vehicles",
                columns: new[] { "TenantId", "OwnerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Vehicles_Owner",
                schema: "fleet",
                table: "Vehicles");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "fleet",
                table: "Vehicles");
        }
    }
}
