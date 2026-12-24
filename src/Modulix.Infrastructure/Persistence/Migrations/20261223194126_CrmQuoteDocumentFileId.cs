using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmQuoteDocumentFileId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                schema: "crm",
                table: "QuoteDocuments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuoteDocuments_Unmoved",
                schema: "crm",
                table: "QuoteDocuments",
                columns: new[] { "TenantId", "CreatedAt" },
                filter: "[FileId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuoteDocuments_Unmoved",
                schema: "crm",
                table: "QuoteDocuments");

            migrationBuilder.DropColumn(
                name: "FileId",
                schema: "crm",
                table: "QuoteDocuments");
        }
    }
}
