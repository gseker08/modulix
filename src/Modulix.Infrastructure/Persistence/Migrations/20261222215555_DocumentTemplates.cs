using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentTemplates",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NameKey = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ScopeKey = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    EntityKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    DocumentKind = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Scope = table.Column<byte>(type: "tinyint", nullable: false),
                    TeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    MarginMm = table.Column<int>(type: "int", nullable: false),
                    ShowLogo = table.Column<bool>(type: "bit", nullable: false),
                    ShowPageNumber = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DocumentTemplateTexts",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    BodyHtml = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HeaderText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    FooterText = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentTemplateTexts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentTemplateTexts_DocumentTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalSchema: "core",
                        principalTable: "DocumentTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplates_TenantId_EntityKey_Status",
                schema: "core",
                table: "DocumentTemplates",
                columns: new[] { "TenantId", "EntityKey", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplates_TenantId_ScopeKey_NameKey",
                schema: "core",
                table: "DocumentTemplates",
                columns: new[] { "TenantId", "ScopeKey", "NameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplates_TenantId_UpdatedAt",
                schema: "core",
                table: "DocumentTemplates",
                columns: new[] { "TenantId", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplateTexts_TemplateId",
                schema: "core",
                table: "DocumentTemplateTexts",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentTemplateTexts_TenantId_TemplateId_Language",
                schema: "core",
                table: "DocumentTemplateTexts",
                columns: new[] { "TenantId", "TemplateId", "Language" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "core", "DocumentTemplates");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "DocumentTemplateTexts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "DocumentTemplateTexts");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "DocumentTemplates");

            migrationBuilder.DropTable(
                name: "DocumentTemplateTexts",
                schema: "core");

            migrationBuilder.DropTable(
                name: "DocumentTemplates",
                schema: "core");
        }
    }
}
