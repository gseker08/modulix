using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrderDeliveryEvidenceFileId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                schema: "orders",
                table: "DeliveryEvidence",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryEvidence_Unmoved",
                schema: "orders",
                table: "DeliveryEvidence",
                columns: new[] { "TenantId", "CreatedAt" },
                filter: "[FileId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DeliveryEvidence_Unmoved",
                schema: "orders",
                table: "DeliveryEvidence");

            migrationBuilder.DropColumn(
                name: "FileId",
                schema: "orders",
                table: "DeliveryEvidence");
        }
    }
}
