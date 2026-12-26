using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LogisticsRecordOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                schema: "logistics",
                table: "Trips",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                schema: "logistics",
                table: "TransportRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerId",
                schema: "logistics",
                table: "Shipments",
                type: "uniqueidentifier",
                nullable: true);

            // Mevcut kayıtların sorumlusu oluşturan kullanıcıdır (RLS altında tenant tenant; bilinmeyen boş kalır).
            migrationBuilder.Sql(LogisticsOwnerBackfillSql.AllTenants);

            migrationBuilder.CreateIndex(
                name: "IX_Trips_Owner",
                schema: "logistics",
                table: "Trips",
                columns: new[] { "TenantId", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_TransportRequests_Owner",
                schema: "logistics",
                table: "TransportRequests",
                columns: new[] { "TenantId", "OwnerId" });

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_Owner",
                schema: "logistics",
                table: "Shipments",
                columns: new[] { "TenantId", "OwnerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Trips_Owner",
                schema: "logistics",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_TransportRequests_Owner",
                schema: "logistics",
                table: "TransportRequests");

            migrationBuilder.DropIndex(
                name: "IX_Shipments_Owner",
                schema: "logistics",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "logistics",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "logistics",
                table: "TransportRequests");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                schema: "logistics",
                table: "Shipments");
        }
    }
}
