using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignDynamicsFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ActualEndsOn",
                schema: "marketing",
                table: "Campaigns",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ActualStartsOn",
                schema: "marketing",
                table: "Campaigns",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExpectedResponsePercent",
                schema: "marketing",
                table: "Campaigns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedRevenue",
                schema: "marketing",
                table: "Campaigns",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Message",
                schema: "marketing",
                table: "Campaigns",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MiscCost",
                schema: "marketing",
                table: "Campaigns",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Offer",
                schema: "marketing",
                table: "Campaigns",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PromotionCode",
                schema: "marketing",
                table: "Campaigns",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Type",
                schema: "marketing",
                table: "Campaigns",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Other");

            // Veri taşıma (eski sütunlar kalır).
            migrationBuilder.Sql(CampaignBackfillSql.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActualEndsOn",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "ActualStartsOn",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "ExpectedResponsePercent",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "ExpectedRevenue",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "Message",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "MiscCost",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "Offer",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "PromotionCode",
                schema: "marketing",
                table: "Campaigns");

            migrationBuilder.DropColumn(
                name: "Type",
                schema: "marketing",
                table: "Campaigns");
        }
    }
}
