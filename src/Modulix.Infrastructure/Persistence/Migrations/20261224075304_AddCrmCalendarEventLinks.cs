using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmCalendarEventLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastSyncAttemptAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncError",
                schema: "crm",
                table: "CalendarConnections",
                type: "varchar(100)",
                unicode: false,
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastSyncedAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CalendarEventLinks",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActivityId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ExternalEventId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ContentHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    PushedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarEventLinks", x => x.Id);
                    table.UniqueConstraint("AK_CalendarEventLinks_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateIndex(
                name: "UX_CalendarEventLinks_Activity",
                schema: "crm",
                table: "CalendarEventLinks",
                columns: new[] { "TenantId", "ConnectionId", "ActivityId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "CalendarEventLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "CalendarEventLinks");

            migrationBuilder.DropTable(
                name: "CalendarEventLinks",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "LastSyncAttemptAt",
                schema: "crm",
                table: "CalendarConnections");

            migrationBuilder.DropColumn(
                name: "LastSyncError",
                schema: "crm",
                table: "CalendarConnections");

            migrationBuilder.DropColumn(
                name: "LastSyncedAt",
                schema: "crm",
                table: "CalendarConnections");
        }
    }
}
