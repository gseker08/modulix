using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CoreSanctionsScreening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SanctionsListEntries",
                schema: "platform",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ExternalKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    PrimaryName = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    AliasesJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IdentifiersJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Program = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Fingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ChangedVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RemovedVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsListEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SanctionsListVersions",
                schema: "platform",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ContentSha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    FetchedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    EntryCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsListVersions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SanctionsMatches",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    EntryKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    EntryName = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    MatchKind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Score = table.Column<double>(type: "float", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    SubjectName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SubjectTaxNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    SubjectFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    EntrySnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EntryFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ListVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DetectedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsMatches", x => x.Id);
                    table.UniqueConstraint("AK_SanctionsMatches_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "SanctionsScreeningStates",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScreenedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ScreenedTaxNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ListStamp = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ScreenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsScreeningStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SanctionsSources",
                schema: "platform",
                columns: table => new
                {
                    Source = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CurrentVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LastAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastSuccessAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastErrorCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsSources", x => x.Source);
                });

            migrationBuilder.CreateTable(
                name: "SanctionsDecisions",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Decision = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    DecidedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ListVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntrySnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SanctionsDecisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SanctionsDecisions_SanctionsMatches_TenantId_MatchId",
                        columns: x => new { x.TenantId, x.MatchId },
                        principalSchema: "core",
                        principalTable: "SanctionsMatches",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsDecisions_TenantId_MatchId_DecidedAt",
                schema: "core",
                table: "SanctionsDecisions",
                columns: new[] { "TenantId", "MatchId", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsListEntries_Source_ExternalKey",
                schema: "platform",
                table: "SanctionsListEntries",
                columns: new[] { "Source", "ExternalKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsListVersions_Source_FetchedAt",
                schema: "platform",
                table: "SanctionsListVersions",
                columns: new[] { "Source", "FetchedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsMatches_TenantId_PartyId_Source_EntryKey",
                schema: "core",
                table: "SanctionsMatches",
                columns: new[] { "TenantId", "PartyId", "Source", "EntryKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsMatches_TenantId_Status_DetectedAt",
                schema: "core",
                table: "SanctionsMatches",
                columns: new[] { "TenantId", "Status", "DetectedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SanctionsScreeningStates_TenantId_PartyId",
                schema: "core",
                table: "SanctionsScreeningStates",
                columns: new[] { "TenantId", "PartyId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "core", "SanctionsScreeningStates");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "SanctionsMatches");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "SanctionsDecisions");

            // Yeni izinler: core.settings.manage verilmiş rollere de verilir (mevcut yönetim yetkisi bozulmaz).
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.sanctions.read", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.sanctions.screen", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.sanctions.review", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PermissionGrantSql.Revoke("core.sanctions.read"));
            migrationBuilder.Sql(PermissionGrantSql.Revoke("core.sanctions.screen"));
            migrationBuilder.Sql(PermissionGrantSql.Revoke("core.sanctions.review"));

            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "SanctionsDecisions");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "SanctionsMatches");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "SanctionsScreeningStates");

            migrationBuilder.DropTable(
                name: "SanctionsDecisions",
                schema: "core");

            migrationBuilder.DropTable(
                name: "SanctionsListEntries",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "SanctionsListVersions",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "SanctionsScreeningStates",
                schema: "core");

            migrationBuilder.DropTable(
                name: "SanctionsSources",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "SanctionsMatches",
                schema: "core");
        }
    }
}
