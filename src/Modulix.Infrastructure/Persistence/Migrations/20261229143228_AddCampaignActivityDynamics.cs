using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignActivityDynamics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActivityType",
                schema: "marketing",
                table: "CampaignActivities",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ActualEnd",
                schema: "marketing",
                table: "CampaignActivities",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ActualStart",
                schema: "marketing",
                table: "CampaignActivities",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Channel",
                schema: "marketing",
                table: "CampaignActivities",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Other");

            migrationBuilder.AddColumn<int>(
                name: "ExcludeContactedWithinDays",
                schema: "marketing",
                table: "CampaignActivities",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Priority",
                schema: "marketing",
                table: "CampaignActivities",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Normal");

            migrationBuilder.CreateTable(
                name: "CampaignActivityResults",
                schema: "marketing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActivityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Target = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PersonId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    CrmActivityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DistributedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FirstOpenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CampaignActivityResults", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignDeliveries_TenantId_PersonId_UpdatedAt",
                schema: "marketing",
                table: "CampaignDeliveries",
                columns: new[] { "TenantId", "PersonId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignDeliveries_TenantId_TargetId_UpdatedAt",
                schema: "marketing",
                table: "CampaignDeliveries",
                columns: new[] { "TenantId", "TargetId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignActivityResults_TenantId_PersonId_FirstOpenedAt",
                schema: "marketing",
                table: "CampaignActivityResults",
                columns: new[] { "TenantId", "PersonId", "FirstOpenedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CampaignActivityResults_TenantId_TargetId_FirstOpenedAt",
                schema: "marketing",
                table: "CampaignActivityResults",
                columns: new[] { "TenantId", "TargetId", "FirstOpenedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_CampaignActivityResults_Target",
                schema: "marketing",
                table: "CampaignActivityResults",
                columns: new[] { "TenantId", "ActivityId", "TargetId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "marketing", "CampaignActivityResults");

            // Eski türün kanala taşınması (tür sütunu kalır).
            migrationBuilder.Sql(CampaignActivityBackfillSql.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "marketing", "CampaignActivityResults");

            migrationBuilder.DropTable(
                name: "CampaignActivityResults",
                schema: "marketing");

            migrationBuilder.DropIndex(
                name: "IX_CampaignDeliveries_TenantId_PersonId_UpdatedAt",
                schema: "marketing",
                table: "CampaignDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_CampaignDeliveries_TenantId_TargetId_UpdatedAt",
                schema: "marketing",
                table: "CampaignDeliveries");

            migrationBuilder.DropColumn(
                name: "ActivityType",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "ActualEnd",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "ActualStart",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "Channel",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "ExcludeContactedWithinDays",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "Priority",
                schema: "marketing",
                table: "CampaignActivities");
        }
    }
}
