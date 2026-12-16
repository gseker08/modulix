using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmDuplicateRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DuplicateRules",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    EntityType = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    IgnoreEmpty = table.Column<bool>(type: "bit", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicateRules", x => x.Id);
                    table.UniqueConstraint("AK_DuplicateRules_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "DuplicateRuleConditions",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RuleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Field = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false),
                    Mode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Length = table.Column<int>(type: "int", nullable: true),
                    Position = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicateRuleConditions", x => x.Id);
                    table.UniqueConstraint("AK_DuplicateRuleConditions_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_DuplicateRuleConditions_Length", "[Length] IS NULL OR [Length] BETWEEN 1 AND 50");
                    table.ForeignKey(
                        name: "FK_DuplicateRuleConditions_DuplicateRules_TenantId_RuleId",
                        columns: x => new { x.TenantId, x.RuleId },
                        principalSchema: "crm",
                        principalTable: "DuplicateRules",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateRuleConditions_TenantId_RuleId_Position",
                schema: "crm",
                table: "DuplicateRuleConditions",
                columns: new[] { "TenantId", "RuleId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateRules_TenantId_EntityType_Status",
                schema: "crm",
                table: "DuplicateRules",
                columns: new[] { "TenantId", "EntityType", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicateRules_TenantId_EntityType_Name",
                schema: "crm",
                table: "DuplicateRules",
                columns: new[] { "TenantId", "EntityType", "Name" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DuplicateRules");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "DuplicateRuleConditions");

            // Yeni izinler: core.settings.manage verilmiş rollere de verilir (mevcut yönetim yetkisi bozulmaz).
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.duplicate-rules.manage", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("crm.duplicate-rules.read", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not: Up'ta verilen crm.duplicate-rules.* izinleri geri alınmaz (rol izinleri kalır; izin anahtarı kodda tanımlı olduğundan zararsızdır).
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DuplicateRuleConditions");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "DuplicateRules");

            migrationBuilder.DropTable(
                name: "DuplicateRuleConditions",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "DuplicateRules",
                schema: "crm");
        }
    }
}
