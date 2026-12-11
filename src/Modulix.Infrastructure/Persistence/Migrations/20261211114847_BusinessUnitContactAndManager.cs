using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessUnitContactAndManager : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Address",
                schema: "core",
                table: "BusinessUnits",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Division",
                schema: "core",
                table: "BusinessUnits",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                schema: "core",
                table: "BusinessUnits",
                type: "nvarchar(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                schema: "core",
                table: "BusinessUnits",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Website",
                schema: "core",
                table: "BusinessUnits",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_BusinessUnits_TenantId_ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits",
                columns: new[] { "TenantId", "ManagerMembershipId" });

            migrationBuilder.AddForeignKey(
                name: "FK_BusinessUnits_Memberships_TenantId_ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits",
                columns: new[] { "TenantId", "ManagerMembershipId" },
                principalSchema: "platform",
                principalTable: "Memberships",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BusinessUnits_Memberships_TenantId_ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropIndex(
                name: "IX_BusinessUnits_TenantId_ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "Address",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "Division",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "Email",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "ManagerMembershipId",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "Phone",
                schema: "core",
                table: "BusinessUnits");

            migrationBuilder.DropColumn(
                name: "Website",
                schema: "core",
                table: "BusinessUnits");
        }
    }
}
