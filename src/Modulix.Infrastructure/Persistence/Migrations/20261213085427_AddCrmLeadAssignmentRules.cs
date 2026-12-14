using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmLeadAssignmentRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssignedByRuleId",
                schema: "crm",
                table: "Leads",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "LeadAssignmentRules",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SectorKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CampaignId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Priority = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    Distribution = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    MaxOpenLeads = table.Column<int>(type: "int", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeadAssignmentRules", x => x.Id);
                    table.UniqueConstraint("AK_LeadAssignmentRules_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_LeadAssignmentRules_Values", "[Position] >= 0 AND ([MaxOpenLeads] IS NULL OR [MaxOpenLeads] > 0)");
                });

            migrationBuilder.CreateTable(
                name: "LeadAssignmentRuleMembers",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeadAssignmentRuleMembers", x => x.Id);
                    table.UniqueConstraint("AK_LeadAssignmentRuleMembers_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_LeadAssignmentRuleMembers_LeadAssignmentRules_TenantId_RuleId",
                        columns: x => new { x.TenantId, x.RuleId },
                        principalSchema: "crm",
                        principalTable: "LeadAssignmentRules",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Leads_TenantId_AssignedByRuleId_OwnerId",
                schema: "crm",
                table: "Leads",
                columns: new[] { "TenantId", "AssignedByRuleId", "OwnerId" },
                filter: "[AssignedByRuleId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignmentRuleMembers_TenantId_UserId",
                schema: "crm",
                table: "LeadAssignmentRuleMembers",
                columns: new[] { "TenantId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "UX_LeadAssignmentRuleMembers_User",
                schema: "crm",
                table: "LeadAssignmentRuleMembers",
                columns: new[] { "TenantId", "RuleId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LeadAssignmentRules_TenantId_IsActive_Position",
                schema: "crm",
                table: "LeadAssignmentRules",
                columns: new[] { "TenantId", "IsActive", "Position" });

            migrationBuilder.CreateIndex(
                name: "UX_LeadAssignmentRules_Name",
                schema: "crm",
                table: "LeadAssignmentRules",
                columns: new[] { "TenantId", "Name" },
                unique: true);
        
            // Yeni tenant tabloları satır düzeyi güvenlik politikasına eklenir.
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "LeadAssignmentRules");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "LeadAssignmentRuleMembers");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "LeadAssignmentRuleMembers");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "LeadAssignmentRules");

            migrationBuilder.DropTable(
                name: "LeadAssignmentRuleMembers",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "LeadAssignmentRules",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_Leads_TenantId_AssignedByRuleId_OwnerId",
                schema: "crm",
                table: "Leads");

            migrationBuilder.DropColumn(
                name: "AssignedByRuleId",
                schema: "crm",
                table: "Leads");
        }
    }
}
