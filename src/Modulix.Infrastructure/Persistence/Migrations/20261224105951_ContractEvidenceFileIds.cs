using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ContractEvidenceFileIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                schema: "contracts",
                table: "ContractSignatureFiles",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FileId",
                schema: "contracts",
                table: "ContractCommitmentFiles",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContractSignatureFiles_Unmoved",
                schema: "contracts",
                table: "ContractSignatureFiles",
                columns: new[] { "TenantId", "CreatedAt" },
                filter: "[FileId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ContractCommitmentFiles_Unmoved",
                schema: "contracts",
                table: "ContractCommitmentFiles",
                columns: new[] { "TenantId", "CreatedAt" },
                filter: "[FileId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContractSignatureFiles_Unmoved",
                schema: "contracts",
                table: "ContractSignatureFiles");

            migrationBuilder.DropIndex(
                name: "IX_ContractCommitmentFiles_Unmoved",
                schema: "contracts",
                table: "ContractCommitmentFiles");

            migrationBuilder.DropColumn(
                name: "FileId",
                schema: "contracts",
                table: "ContractSignatureFiles");

            migrationBuilder.DropColumn(
                name: "FileId",
                schema: "contracts",
                table: "ContractCommitmentFiles");
        }
    }
}
