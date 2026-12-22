using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BulkDeletes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BulkDeleteJobs",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EntityType = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Criteria = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    AgeMonths = table.Column<int>(type: "int", nullable: true),
                    Mode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Recurrence = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    NextRunAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    StopReason = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxPerRun = table.Column<int>(type: "int", nullable: false),
                    ConfirmedCount = table.Column<int>(type: "int", nullable: false),
                    CriteriaHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    NotifyOwner = table.Column<bool>(type: "bit", nullable: false),
                    TotalDeleted = table.Column<int>(type: "int", nullable: false),
                    TotalSkipped = table.Column<int>(type: "int", nullable: false),
                    TotalFailed = table.Column<int>(type: "int", nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkDeleteJobs", x => x.Id);
                    table.UniqueConstraint("AK_BulkDeleteJobs_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "BulkDeleteRuns",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Slot = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastHeartbeatAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Matched = table.Column<int>(type: "int", nullable: false),
                    Deleted = table.Column<int>(type: "int", nullable: false),
                    Skipped = table.Column<int>(type: "int", nullable: false),
                    Failed = table.Column<int>(type: "int", nullable: false),
                    Remaining = table.Column<int>(type: "int", nullable: false),
                    StopReason = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    Mode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkDeleteRuns", x => x.Id);
                    table.UniqueConstraint("AK_BulkDeleteRuns_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_BulkDeleteRuns_BulkDeleteJobs_TenantId_JobId",
                        columns: x => new { x.TenantId, x.JobId },
                        principalSchema: "crm",
                        principalTable: "BulkDeleteJobs",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BulkDeleteRunItems",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Outcome = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BulkDeleteRunItems", x => x.Id);
                    table.UniqueConstraint("AK_BulkDeleteRunItems_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_BulkDeleteRunItems_BulkDeleteRuns_TenantId_RunId",
                        columns: x => new { x.TenantId, x.RunId },
                        principalSchema: "crm",
                        principalTable: "BulkDeleteRuns",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BulkDeleteJobs_TenantId_Status_NextRunAt",
                schema: "crm",
                table: "BulkDeleteJobs",
                columns: new[] { "TenantId", "Status", "NextRunAt" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkDeleteRunItems_TenantId_RunId",
                schema: "crm",
                table: "BulkDeleteRunItems",
                columns: new[] { "TenantId", "RunId" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkDeleteRuns_JobId_Slot",
                schema: "crm",
                table: "BulkDeleteRuns",
                columns: new[] { "JobId", "Slot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BulkDeleteRuns_TenantId_JobId",
                schema: "crm",
                table: "BulkDeleteRuns",
                columns: new[] { "TenantId", "JobId" });

            migrationBuilder.CreateIndex(
                name: "IX_BulkDeleteRuns_TenantId_StartedAt",
                schema: "crm",
                table: "BulkDeleteRuns",
                columns: new[] { "TenantId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_BulkDeleteRuns_TenantId_Running",
                schema: "crm",
                table: "BulkDeleteRuns",
                column: "TenantId",
                unique: true,
                filter: "[Status] = 'Running'");

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "BulkDeleteJobs");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "BulkDeleteRuns");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "BulkDeleteRunItems");

            // Yeni izinler: core.settings.manage verilmiş rollere de verilir (mevcut yönetim yetkisi bozulmaz).
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.bulk-deletes.run", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.bulk-deletes.read", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not: Up'ta verilen crm.bulk-deletes.* izinleri geri alınmaz (anahtar kodda tanımlı olduğundan zararsızdır).
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "BulkDeleteRunItems");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "BulkDeleteRuns");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "BulkDeleteJobs");

            migrationBuilder.DropTable(
                name: "BulkDeleteRunItems",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "BulkDeleteRuns",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "BulkDeleteJobs",
                schema: "crm");
        }
    }
}
