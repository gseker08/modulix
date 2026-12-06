using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WebhookRotationAndAutoDisable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AutoDisabledAt",
                schema: "core",
                table: "WebhookEndpoints",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ConsecutiveFailures",
                schema: "core",
                table: "WebhookEndpoints",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PreviousProtectedSecret",
                schema: "core",
                table: "WebhookEndpoints",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PreviousSecretExpiresAt",
                schema: "core",
                table: "WebhookEndpoints",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutoDisabledAt",
                schema: "core",
                table: "WebhookEndpoints");

            migrationBuilder.DropColumn(
                name: "ConsecutiveFailures",
                schema: "core",
                table: "WebhookEndpoints");

            migrationBuilder.DropColumn(
                name: "PreviousProtectedSecret",
                schema: "core",
                table: "WebhookEndpoints");

            migrationBuilder.DropColumn(
                name: "PreviousSecretExpiresAt",
                schema: "core",
                table: "WebhookEndpoints");
        }
    }
}
