using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrackingLinkNotify : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NotifiedStatus",
                schema: "logistics",
                table: "ShipmentTrackingLinks",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NotifyEmail",
                schema: "logistics",
                table: "ShipmentTrackingLinks",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_ShipmentTrackingLinks_ActiveMain",
                schema: "logistics",
                table: "ShipmentTrackingLinks",
                columns: new[] { "TenantId", "ShipmentId" },
                unique: true,
                filter: "[RevokedAt] IS NULL AND [NotifiedStatus] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ShipmentTrackingLinks_Notified",
                schema: "logistics",
                table: "ShipmentTrackingLinks",
                columns: new[] { "TenantId", "ShipmentId", "NotifiedStatus" },
                unique: true,
                filter: "[NotifiedStatus] IS NOT NULL");

            // Yeni dizinler kurulduktan sonra eski dizin düşer (geriye uyumlu sıra).
            migrationBuilder.DropIndex(
                name: "UX_ShipmentTrackingLinks_Active",
                schema: "logistics",
                table: "ShipmentTrackingLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_ShipmentTrackingLinks_ActiveMain",
                schema: "logistics",
                table: "ShipmentTrackingLinks");

            migrationBuilder.DropIndex(
                name: "UX_ShipmentTrackingLinks_Notified",
                schema: "logistics",
                table: "ShipmentTrackingLinks");

            migrationBuilder.DropColumn(
                name: "NotifiedStatus",
                schema: "logistics",
                table: "ShipmentTrackingLinks");

            migrationBuilder.DropColumn(
                name: "NotifyEmail",
                schema: "logistics",
                table: "ShipmentTrackingLinks");

            migrationBuilder.CreateIndex(
                name: "UX_ShipmentTrackingLinks_Active",
                schema: "logistics",
                table: "ShipmentTrackingLinks",
                columns: new[] { "TenantId", "ShipmentId" },
                unique: true,
                filter: "[RevokedAt] IS NULL");
        }
    }
}
