using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ContractDocumentFileId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                schema: "contracts",
                table: "ContractDocuments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContractDocuments_Unmoved",
                schema: "contracts",
                table: "ContractDocuments",
                columns: new[] { "TenantId", "CreatedAt" },
                filter: "[FileId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContractDocuments_Unmoved",
                schema: "contracts",
                table: "ContractDocuments");

            migrationBuilder.DropColumn(
                name: "FileId",
                schema: "contracts",
                table: "ContractDocuments");
        }
    }
}
