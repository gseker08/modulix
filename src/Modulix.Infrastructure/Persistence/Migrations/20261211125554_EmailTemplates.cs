using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailTemplates",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    EntityKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    UsageLabel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Scope = table.Column<byte>(type: "tinyint", nullable: false),
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmailTemplateTexts",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    BodyHtml = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailTemplateTexts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmailTemplateTexts_EmailTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalSchema: "core",
                        principalTable: "EmailTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailTemplates_TenantId_ScopeKey_NameKey",
                schema: "core",
                table: "EmailTemplates",
                columns: new[] { "TenantId", "ScopeKey", "NameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailTemplates_TenantId_UpdatedAt",
                schema: "core",
                table: "EmailTemplates",
                columns: new[] { "TenantId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailTemplateTexts_TemplateId",
                schema: "core",
                table: "EmailTemplateTexts",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailTemplateTexts_TenantId_TemplateId_Language",
                schema: "core",
                table: "EmailTemplateTexts",
                columns: new[] { "TenantId", "TemplateId", "Language" },
                unique: true);

            // Tenant tabloları Row-Level Security politikasına eklenir (ADR-0066).
            TenantIsolationSql.AddTable(migrationBuilder, "core", "EmailTemplates");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "EmailTemplateTexts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "EmailTemplateTexts");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "EmailTemplates");
            migrationBuilder.DropTable(
                name: "EmailTemplateTexts",
                schema: "core");

            migrationBuilder.DropTable(
                name: "EmailTemplates",
                schema: "core");
        }
    }
}
