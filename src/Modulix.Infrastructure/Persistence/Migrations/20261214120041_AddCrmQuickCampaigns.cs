using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmQuickCampaigns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "QuickCampaignId",
                schema: "crm",
                table: "Activities",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuickCampaigns",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    ActivityType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerMode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    DueAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TargetType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TotalCount = table.Column<int>(type: "int", nullable: false),
                    CreatedCount = table.Column<int>(type: "int", nullable: false),
                    SkippedCount = table.Column<int>(type: "int", nullable: false),
                    FailedCount = table.Column<int>(type: "int", nullable: false),
                    RunBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickCampaigns", x => x.Id);
                    table.UniqueConstraint("AK_QuickCampaigns_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_QuickCampaigns_Counts", "[TotalCount] >= 0 AND [CreatedCount] >= 0 AND [SkippedCount] >= 0 AND [FailedCount] >= 0 AND [CreatedCount] + [SkippedCount] + [FailedCount] = [TotalCount]");
                });

            migrationBuilder.CreateTable(
                name: "QuickCampaignTargets",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QuickCampaignId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    ActivityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuickCampaignTargets", x => x.Id);
                    table.UniqueConstraint("AK_QuickCampaignTargets_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_QuickCampaignTargets_QuickCampaigns_TenantId_QuickCampaignId",
                        columns: x => new { x.TenantId, x.QuickCampaignId },
                        principalSchema: "crm",
                        principalTable: "QuickCampaigns",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Activities_QuickCampaign",
                schema: "crm",
                table: "Activities",
                columns: new[] { "TenantId", "QuickCampaignId" },
                filter: "[QuickCampaignId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QuickCampaigns_CreatedAt",
                schema: "crm",
                table: "QuickCampaigns",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_QuickCampaignTargets_Target",
                schema: "crm",
                table: "QuickCampaignTargets",
                columns: new[] { "TenantId", "QuickCampaignId", "TargetType", "TargetId" },
                unique: true);

            // Yeni tenant tabloları satır düzeyi güvenlik politikasına eklenir.
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "QuickCampaigns");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "QuickCampaignTargets");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "QuickCampaignTargets");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "QuickCampaigns");

            migrationBuilder.DropTable(
                name: "QuickCampaignTargets",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "QuickCampaigns",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_Activities_QuickCampaign",
                schema: "crm",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "QuickCampaignId",
                schema: "crm",
                table: "Activities");
        }
    }
}
