using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesTargetTeamScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Geriye uyumlu sıra: önce yeni sütun (null), sonra yeni CHECK'ler geçici adla eklenir (eski kod yalnız eski değerleri yazar ve yenilerini de sağlar),
            // sonra eski CHECK'ler düşer ve yeniler asıl adına çevrilir; indeks ScopeTeamId ile yeniden kurulur.
            migrationBuilder.AddColumn<Guid>(
                name: "ScopeTeamId",
                schema: "crm",
                table: "SalesTargets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Currency_v2",
                schema: "crm",
                table: "SalesTargets",
                sql: "([Metric] IN ('WonAmount','OpenPipelineAmount') AND [Currency] IS NOT NULL) OR ([Metric] IN ('WonCount','CreatedLeadCount','ConvertedLeadCount','ActivityCount') AND [Currency] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Metric_v2",
                schema: "crm",
                table: "SalesTargets",
                sql: "[Metric] IN ('WonAmount','WonCount','OpenPipelineAmount','CreatedLeadCount','ConvertedLeadCount','ActivityCount')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Scope_v2",
                schema: "crm",
                table: "SalesTargets",
                sql: "([ScopeType] = 'Tenant' AND [ScopeUserId] IS NULL AND [ScopeTeamId] IS NULL) OR ([ScopeType] = 'User' AND [ScopeUserId] IS NOT NULL AND [ScopeTeamId] IS NULL) OR ([ScopeType] = 'Team' AND [ScopeTeamId] IS NOT NULL AND [ScopeUserId] IS NULL)");

            migrationBuilder.DropCheckConstraint(name: "CK_SalesTargets_Currency", schema: "crm", table: "SalesTargets");
            migrationBuilder.DropCheckConstraint(name: "CK_SalesTargets_Metric", schema: "crm", table: "SalesTargets");
            migrationBuilder.DropCheckConstraint(name: "CK_SalesTargets_Scope", schema: "crm", table: "SalesTargets");

            migrationBuilder.Sql("EXEC sp_rename N'crm.CK_SalesTargets_Currency_v2', N'CK_SalesTargets_Currency', N'OBJECT';");
            migrationBuilder.Sql("EXEC sp_rename N'crm.CK_SalesTargets_Metric_v2', N'CK_SalesTargets_Metric', N'OBJECT';");
            migrationBuilder.Sql("EXEC sp_rename N'crm.CK_SalesTargets_Scope_v2', N'CK_SalesTargets_Scope', N'OBJECT';");

            migrationBuilder.DropIndex(
                name: "UX_SalesTargets_Slot",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.CreateIndex(
                name: "UX_SalesTargets_Slot",
                schema: "crm",
                table: "SalesTargets",
                columns: new[] { "TenantId", "Metric", "ScopeType", "ScopeUserId", "ScopeTeamId", "Currency", "PeriodStart" },
                unique: true,
                filter: "[ScopeType] <> 'Tenant'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_SalesTargets_Slot",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesTargets_Currency",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesTargets_Metric",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesTargets_Scope",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.DropColumn(
                name: "ScopeTeamId",
                schema: "crm",
                table: "SalesTargets");

            migrationBuilder.CreateIndex(
                name: "UX_SalesTargets_Slot",
                schema: "crm",
                table: "SalesTargets",
                columns: new[] { "TenantId", "Metric", "ScopeType", "ScopeUserId", "Currency", "PeriodStart" },
                unique: true,
                filter: "[ScopeUserId] IS NOT NULL AND [Currency] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Currency",
                schema: "crm",
                table: "SalesTargets",
                sql: "([Metric] = 'WonAmount' AND [Currency] IS NOT NULL) OR ([Metric] = 'WonCount' AND [Currency] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Metric",
                schema: "crm",
                table: "SalesTargets",
                sql: "[Metric] IN ('WonAmount','WonCount')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesTargets_Scope",
                schema: "crm",
                table: "SalesTargets",
                sql: "([ScopeType] = 'Tenant' AND [ScopeUserId] IS NULL) OR ([ScopeType] = 'User' AND [ScopeUserId] IS NOT NULL)");
        }
    }
}
