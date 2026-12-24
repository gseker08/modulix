using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmCalendarChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NotifiedAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CalendarChannels",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CalendarId = table.Column<string>(type: "varchar(512)", unicode: false, maxLength: 512, nullable: true),
                    ChannelId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ExternalResourceId = table.Column<string>(type: "varchar(512)", unicode: false, maxLength: 512, nullable: true),
                    SecretHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarChannels", x => x.Id);
                    table.UniqueConstraint("AK_CalendarChannels_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarChannels_Resource",
                schema: "crm",
                table: "CalendarChannels",
                columns: new[] { "TenantId", "ExternalResourceId" });

            migrationBuilder.CreateIndex(
                name: "UX_CalendarChannels_Calendar",
                schema: "crm",
                table: "CalendarChannels",
                columns: new[] { "TenantId", "ConnectionId", "CalendarId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_CalendarChannels_Channel",
                schema: "crm",
                table: "CalendarChannels",
                columns: new[] { "TenantId", "ChannelId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "CalendarChannels");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "CalendarChannels");

            migrationBuilder.DropTable(
                name: "CalendarChannels",
                schema: "crm");

            migrationBuilder.DropColumn(
                name: "NotifiedAt",
                schema: "crm",
                table: "CalendarConnections");
        }
    }
}
