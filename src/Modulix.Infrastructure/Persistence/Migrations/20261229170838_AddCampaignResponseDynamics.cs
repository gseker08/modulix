using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCampaignResponseDynamics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Channel",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuestCompanyName",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuestEmail",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuestFirstName",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuestLastName",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GuestPhone",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OpportunityId",
                schema: "marketing",
                table: "CampaignResponses",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PromotionCode",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponderKind",
                schema: "marketing",
                table: "CampaignResponses",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceActivityId",
                schema: "marketing",
                table: "CampaignResponses",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Channel",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "GuestCompanyName",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "GuestEmail",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "GuestFirstName",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "GuestLastName",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "GuestPhone",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "OpportunityId",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "PromotionCode",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "ResponderKind",
                schema: "marketing",
                table: "CampaignResponses");

            migrationBuilder.DropColumn(
                name: "SourceActivityId",
                schema: "marketing",
                table: "CampaignResponses");
        }
    }
}
