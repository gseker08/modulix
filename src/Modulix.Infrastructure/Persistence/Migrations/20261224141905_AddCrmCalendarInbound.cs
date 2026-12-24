using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmCalendarInbound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DetachedAt",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExternalUpdatedAt",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SyncedFieldsHash",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InboundCursorAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DetachedAt",
                schema: "crm",
                table: "CalendarEventLinks");

            migrationBuilder.DropColumn(
                name: "ExternalUpdatedAt",
                schema: "crm",
                table: "CalendarEventLinks");

            migrationBuilder.DropColumn(
                name: "SyncedFieldsHash",
                schema: "crm",
                table: "CalendarEventLinks");

            migrationBuilder.DropColumn(
                name: "InboundCursorAt",
                schema: "crm",
                table: "CalendarConnections");
        }
    }
}
