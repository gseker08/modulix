using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantEmailSmtp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SmtpAlertedAt",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SmtpConsecutiveFailures",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "SmtpEnabled",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SmtpFromAddress",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpHost",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpPasswordProtected",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SmtpPort",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpSecurity",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpState",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<bool>(
                name: "SmtpTestOk",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SmtpTestedAt",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpTestedFingerprint",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpUserName",
                schema: "platform",
                table: "TenantEmailSettings",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SmtpAlertedAt",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpConsecutiveFailures",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpEnabled",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpFromAddress",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpHost",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpPasswordProtected",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpPort",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpSecurity",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpState",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpTestOk",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpTestedAt",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpTestedFingerprint",
                schema: "platform",
                table: "TenantEmailSettings");

            migrationBuilder.DropColumn(
                name: "SmtpUserName",
                schema: "platform",
                table: "TenantEmailSettings");
        }
    }
}
