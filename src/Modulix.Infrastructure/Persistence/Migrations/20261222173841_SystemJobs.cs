using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SystemJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "JobRuns",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    DurationMs = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Trigger = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ProcessedCount = table.Column<int>(type: "int", nullable: true),
                    ErrorCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Message = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JobStates",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsPaused = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    PausedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastRunAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastStatus = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    LastProcessedCount = table.Column<int>(type: "int", nullable: true),
                    LastErrorCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    LastMessage = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    LastDurationMs = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobRuns_StartedAt",
                schema: "core",
                table: "JobRuns",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_JobRuns_TenantId_JobKey_StartedAt",
                schema: "core",
                table: "JobRuns",
                columns: new[] { "TenantId", "JobKey", "StartedAt" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "IX_JobRuns_TenantId_StartedAt",
                schema: "core",
                table: "JobRuns",
                columns: new[] { "TenantId", "StartedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_JobStates_TenantId_JobKey",
                schema: "core",
                table: "JobStates",
                columns: new[] { "TenantId", "JobKey" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "core", "JobRuns");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "JobStates");

            // Yeni izinler: core.settings.manage verilmiş rollere de verilir (mevcut yönetim yetkisi bozulmaz).
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.jobs.read", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.jobs.manage", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "JobStates");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "JobRuns");

            migrationBuilder.DropTable(
                name: "JobRuns",
                schema: "core");

            migrationBuilder.DropTable(
                name: "JobStates",
                schema: "core");
        }
    }
}
