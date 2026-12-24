using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrmMicrosoftCalendar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ExternalEventId",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "varchar(512)",
                unicode: false,
                maxLength: 512,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(64)",
                oldUnicode: false,
                oldMaxLength: 64);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TokenRefreshedAt",
                schema: "crm",
                table: "CalendarConnections",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Daraltmadan önce sığmayan bağlar (Microsoft kimlikleri) silinir. Güvenlik politikası açıkken oturum değeri olmayan migration
            // satırları göremez; bu yüzden silme süresince kapatılır.
            migrationBuilder.Sql("ALTER SECURITY POLICY [core].[TenantIsolationPolicy] WITH (STATE = OFF);");
            migrationBuilder.Sql("DELETE FROM [crm].[CalendarEventLinks] WHERE LEN([ExternalEventId]) > 64;");
            migrationBuilder.Sql("ALTER SECURITY POLICY [core].[TenantIsolationPolicy] WITH (STATE = ON);");

            migrationBuilder.DropColumn(
                name: "TokenRefreshedAt",
                schema: "crm",
                table: "CalendarConnections");

            migrationBuilder.AlterColumn<string>(
                name: "ExternalEventId",
                schema: "crm",
                table: "CalendarEventLinks",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(512)",
                oldUnicode: false,
                oldMaxLength: 512);
        }
    }
}
