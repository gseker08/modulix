using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignActivityDistribution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DistributedAt",
                schema: "marketing",
                table: "CampaignActivities",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DistributedCount",
                schema: "marketing",
                table: "CampaignActivities",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DistributedAt",
                schema: "marketing",
                table: "CampaignActivities");

            migrationBuilder.DropColumn(
                name: "DistributedCount",
                schema: "marketing",
                table: "CampaignActivities");
        }
    }
}
