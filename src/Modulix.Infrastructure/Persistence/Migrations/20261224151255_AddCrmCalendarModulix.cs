using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmCalendarModulix : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalCalendarId",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "varchar(512)",
                unicode: false,
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ModulixCalendarId",
                schema: "crm",
                table: "CalendarConnections",
                type: "varchar(512)",
                unicode: false,
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ModulixCalendarMissingAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ModulixCursorAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_CalendarEventLinks_ModulixEvent",
                schema: "crm",
                table: "CalendarEventLinks",
                columns: new[] { "TenantId", "ConnectionId", "ExternalEventId" },
                unique: true,
                filter: "[ExternalCalendarId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_CalendarEventLinks_ModulixEvent",
                schema: "crm",
                table: "CalendarEventLinks");

            migrationBuilder.DropColumn(
                name: "ExternalCalendarId",
                schema: "crm",
                table: "CalendarEventLinks");

            migrationBuilder.DropColumn(
                name: "ModulixCalendarId",
                schema: "crm",
                table: "CalendarConnections");

            migrationBuilder.DropColumn(
                name: "ModulixCalendarMissingAt",
                schema: "crm",
                table: "CalendarConnections");

            migrationBuilder.DropColumn(
                name: "ModulixCursorAt",
                schema: "crm",
                table: "CalendarConnections");
        }
    }
}
