using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmSalesSequences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SequenceEnrollmentId",
                schema: "crm",
                table: "Activities",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SequenceStepPosition",
                schema: "crm",
                table: "Activities",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SalesSequences",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    TargetType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DayMode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesSequences", x => x.Id);
                    table.UniqueConstraint("AK_SalesSequences_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "SalesSequenceEnrollments",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SequenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LeadId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OpportunityId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    EndReason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    CurrentPosition = table.Column<int>(type: "int", nullable: false),
                    CurrentDueAt = table.Column<DateOnly>(type: "date", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesSequenceEnrollments", x => x.Id);
                    table.UniqueConstraint("AK_SalesSequenceEnrollments_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_SalesSequenceEnrollments_Target", "([LeadId] IS NOT NULL AND [OpportunityId] IS NULL) OR ([LeadId] IS NULL AND [OpportunityId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_SalesSequenceEnrollments_Leads_TenantId_LeadId",
                        columns: x => new { x.TenantId, x.LeadId },
                        principalSchema: "crm",
                        principalTable: "Leads",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesSequenceEnrollments_Opportunities_TenantId_OpportunityId",
                        columns: x => new { x.TenantId, x.OpportunityId },
                        principalSchema: "crm",
                        principalTable: "Opportunities",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesSequenceEnrollments_SalesSequences_TenantId_SequenceId",
                        columns: x => new { x.TenantId, x.SequenceId },
                        principalSchema: "crm",
                        principalTable: "SalesSequences",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SalesSequenceSteps",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SequenceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Instructions = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    WaitDays = table.Column<int>(type: "int", nullable: false),
                    RequireOutcome = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesSequenceSteps", x => x.Id);
                    table.UniqueConstraint("AK_SalesSequenceSteps_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_SalesSequenceSteps_Values", "[Position] > 0 AND [WaitDays] >= 0 AND [WaitDays] <= 90");
                    table.ForeignKey(
                        name: "FK_SalesSequenceSteps_SalesSequences_TenantId_SequenceId",
                        columns: x => new { x.TenantId, x.SequenceId },
                        principalSchema: "crm",
                        principalTable: "SalesSequences",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_Activities_SequenceStep",
                schema: "crm",
                table: "Activities",
                columns: new[] { "TenantId", "SequenceEnrollmentId", "SequenceStepPosition" },
                unique: true,
                filter: "[SequenceEnrollmentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesSequenceEnrollments_Due",
                schema: "crm",
                table: "SalesSequenceEnrollments",
                columns: new[] { "TenantId", "CurrentDueAt" },
                filter: "[Status] = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_SalesSequenceEnrollments_TenantId_SequenceId",
                schema: "crm",
                table: "SalesSequenceEnrollments",
                columns: new[] { "TenantId", "SequenceId" });

            migrationBuilder.CreateIndex(
                name: "UX_SalesSequenceEnrollments_ActiveLead",
                schema: "crm",
                table: "SalesSequenceEnrollments",
                columns: new[] { "TenantId", "LeadId" },
                unique: true,
                filter: "[Status] = 'Active' AND [LeadId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_SalesSequenceEnrollments_ActiveOpportunity",
                schema: "crm",
                table: "SalesSequenceEnrollments",
                columns: new[] { "TenantId", "OpportunityId" },
                unique: true,
                filter: "[Status] = 'Active' AND [OpportunityId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesSequences_TenantId_Status",
                schema: "crm",
                table: "SalesSequences",
                columns: new[] { "TenantId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_SalesSequences_Name",
                schema: "crm",
                table: "SalesSequences",
                columns: new[] { "TenantId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_SalesSequenceSteps_Position",
                schema: "crm",
                table: "SalesSequenceSteps",
                columns: new[] { "TenantId", "SequenceId", "Position" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Activities_SalesSequenceEnrollments_TenantId_SequenceEnrollmentId",
                schema: "crm",
                table: "Activities",
                columns: new[] { "TenantId", "SequenceEnrollmentId" },
                principalSchema: "crm",
                principalTable: "SalesSequenceEnrollments",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            // Yeni tenant tabloları satır düzeyi güvenlik politikasına eklenir.
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SalesSequences");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SalesSequenceSteps");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SalesSequenceEnrollments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SalesSequenceEnrollments");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SalesSequenceSteps");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SalesSequences");

            migrationBuilder.DropForeignKey(
                name: "FK_Activities_SalesSequenceEnrollments_TenantId_SequenceEnrollmentId",
                schema: "crm",
                table: "Activities");

            migrationBuilder.DropTable(
                name: "SalesSequenceEnrollments",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "SalesSequenceSteps",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "SalesSequences",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "UX_Activities_SequenceStep",
                schema: "crm",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "SequenceEnrollmentId",
                schema: "crm",
                table: "Activities");

            migrationBuilder.DropColumn(
                name: "SequenceStepPosition",
                schema: "crm",
                table: "Activities");
        }
    }
}
