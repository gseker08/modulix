using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DuplicateScans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DuplicateDismissals",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityType = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    LowId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HighId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DismissedByMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicateDismissals", x => x.Id);
                    table.UniqueConstraint("AK_DuplicateDismissals_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "DuplicateScans",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityType = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    StartedByMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReadCount = table.Column<int>(type: "int", nullable: false),
                    GroupCount = table.Column<int>(type: "int", nullable: false),
                    RuleSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsPartial = table.Column<bool>(type: "bit", nullable: false),
                    PartialReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicateScans", x => x.Id);
                    table.UniqueConstraint("AK_DuplicateScans_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "DuplicateScanGroups",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Strength = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    RuleNames = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MemberIds = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicateScanGroups", x => x.Id);
                    table.UniqueConstraint("AK_DuplicateScanGroups_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_DuplicateScanGroups_DuplicateScans_TenantId_ScanId",
                        columns: x => new { x.TenantId, x.ScanId },
                        principalSchema: "crm",
                        principalTable: "DuplicateScans",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateDismissals_TenantId_EntityType_LowId_HighId",
                schema: "crm",
                table: "DuplicateDismissals",
                columns: new[] { "TenantId", "EntityType", "LowId", "HighId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateScanGroups_TenantId_ScanId_Position",
                schema: "crm",
                table: "DuplicateScanGroups",
                columns: new[] { "TenantId", "ScanId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateScans_TenantId_EntityType_StartedAt",
                schema: "crm",
                table: "DuplicateScans",
                columns: new[] { "TenantId", "EntityType", "StartedAt" });

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DuplicateScans");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DuplicateScanGroups");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DuplicateDismissals");

            // Yeni izinler: core.settings.manage verilmiş rollere de verilir (mevcut yönetim yetkisi bozulmaz).
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.duplicate-scans.run", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.duplicate-scans.read", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not: Up'ta verilen crm.duplicate-scans.* izinleri geri alınmaz (rol izinleri kalır; izin anahtarı kodda tanımlı olduğundan zararsızdır).
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DuplicateDismissals");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DuplicateScanGroups");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DuplicateScans");

            migrationBuilder.DropTable(
                name: "DuplicateDismissals",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "DuplicateScanGroups",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "DuplicateScans",
                schema: "crm");
        }
    }
}
