using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmailSignatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailSignatures",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<byte>(type: "tinyint", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    BodyHtml = table.Column<string>(type: "nvarchar(max)", maxLength: 20000, nullable: false),
                    IsDefault = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailSignatures", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailSignatures_Organization",
                schema: "core",
                table: "EmailSignatures",
                column: "TenantId",
                unique: true,
                filter: "[Kind] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_EmailSignatures_Owner",
                schema: "core",
                table: "EmailSignatures",
                columns: new[] { "TenantId", "OwnerUserId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailSignatures_UserDefault",
                schema: "core",
                table: "EmailSignatures",
                columns: new[] { "TenantId", "OwnerUserId" },
                unique: true,
                filter: "[Kind] = 2 AND [IsDefault] = 1");

            // Tenant tablosu Row-Level Security politikasına eklenir (ADR-0066).
            TenantIsolationSql.AddTable(migrationBuilder, "core", "EmailSignatures");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "EmailSignatures");
            migrationBuilder.DropTable(
                name: "EmailSignatures",
                schema: "core");
        }
    }
}
