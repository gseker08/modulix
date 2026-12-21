using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SalesDocuments",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DocumentType = table.Column<string>(type: "varchar(30)", unicode: false, maxLength: 30, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ValidFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    ValidTo = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesDocuments", x => x.Id);
                    table.UniqueConstraint("AK_SalesDocuments_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "SalesDocumentLinks",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SalesDocumentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LinkType = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TargetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesDocumentLinks", x => x.Id);
                    table.UniqueConstraint("AK_SalesDocumentLinks_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_SalesDocumentLinks_SalesDocuments_TenantId_SalesDocumentId",
                        columns: x => new { x.TenantId, x.SalesDocumentId },
                        principalSchema: "crm",
                        principalTable: "SalesDocuments",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesDocumentLinks_TenantId_LinkType_TargetId",
                schema: "crm",
                table: "SalesDocumentLinks",
                columns: new[] { "TenantId", "LinkType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesDocumentLinks_TenantId_SalesDocumentId_LinkType_TargetId",
                schema: "crm",
                table: "SalesDocumentLinks",
                columns: new[] { "TenantId", "SalesDocumentId", "LinkType", "TargetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesDocuments_TenantId_Status_DocumentType",
                schema: "crm",
                table: "SalesDocuments",
                columns: new[] { "TenantId", "Status", "DocumentType" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesDocuments_TenantId_ValidTo",
                schema: "crm",
                table: "SalesDocuments",
                columns: new[] { "TenantId", "ValidTo" });

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SalesDocuments");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "SalesDocumentLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SalesDocumentLinks");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "SalesDocuments");

            migrationBuilder.DropTable(
                name: "SalesDocumentLinks",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "SalesDocuments",
                schema: "crm");
        }
    }
}
