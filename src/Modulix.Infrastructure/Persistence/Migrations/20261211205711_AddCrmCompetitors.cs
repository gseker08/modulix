using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmCompetitors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Competitors",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Website = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Description = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Strengths = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Weaknesses = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Opportunities = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Threats = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Competitors", x => x.Id);
                    table.UniqueConstraint("AK_Competitors_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpportunityCompetitors_TenantId_CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors",
                columns: new[] { "TenantId", "CompetitorId" });

            migrationBuilder.CreateIndex(
                name: "UX_Competitors_NormalizedName",
                schema: "crm",
                table: "Competitors",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_OpportunityCompetitors_Competitors_TenantId_CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors",
                columns: new[] { "TenantId", "CompetitorId" },
                principalSchema: "crm",
                principalTable: "Competitors",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "Competitors");

            // Veri taşıma (yalnız ekleme, tekrar çalıştırmak güvenli): fırsat rakibi adlarından tenant başına rakip ana kaydı ve satır bağları.
            migrationBuilder.Sql(CompetitorBackfillSql.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "Competitors");

            migrationBuilder.DropForeignKey(
                name: "FK_OpportunityCompetitors_Competitors_TenantId_CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors");

            migrationBuilder.DropTable(
                name: "Competitors",
                schema: "crm");

            migrationBuilder.DropIndex(
                name: "IX_OpportunityCompetitors_TenantId_CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors");

            migrationBuilder.DropColumn(
                name: "CompetitorId",
                schema: "crm",
                table: "OpportunityCompetitors");
        }
    }
}
