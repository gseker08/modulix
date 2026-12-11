using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantEmailSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ManualRetryCount",
                schema: "platform",
                table: "EmailMessages",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "TenantEmailSettings",
                schema: "platform",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReplyTo = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedByMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantEmailSettings", x => x.TenantId);
                    table.ForeignKey(
                        name: "FK_TenantEmailSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalSchema: "platform",
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // ADR-0067 d1: e-posta izinleri yenidir; kuruluş ayarlarını yönetebilen roller e-posta kimliğini de yönetir ve durumunu görür.
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.email.manage", "core.settings.manage"));
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("core.email.read", "core.settings.manage"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // İki izni rollerden geri alır (Row-Level Security nedeniyle tenant başına oturum değeriyle).
            migrationBuilder.Sql($"""
                DECLARE @TenantId uniqueidentifier;
                DECLARE tenant_cursor CURSOR LOCAL FAST_FORWARD FOR SELECT [Id] FROM [platform].[Tenants];
                OPEN tenant_cursor;
                FETCH NEXT FROM tenant_cursor INTO @TenantId;
                WHILE @@FETCH_STATUS = 0
                BEGIN
                    EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = @TenantId;
                    UPDATE r SET [Permissions] = COALESCE((
                        SELECT N'[' + STRING_AGG(CAST(N'"' + STRING_ESCAPE(j.[value], 'json') + N'"' AS nvarchar(max)), N',')
                            WITHIN GROUP (ORDER BY j.[value] COLLATE Latin1_General_BIN2) + N']'
                        FROM OPENJSON(r.[Permissions]) AS j
                        WHERE j.[value] NOT IN (N'core.email.read', N'core.email.manage')), N'[]')
                    FROM [core].[Roles] AS r
                    WHERE r.[TenantId] = @TenantId AND r.[IsSystem] = 0
                        AND EXISTS (SELECT 1 FROM OPENJSON(r.[Permissions]) AS j WHERE j.[value] IN (N'core.email.read', N'core.email.manage'));
                    FETCH NEXT FROM tenant_cursor INTO @TenantId;
                END
                CLOSE tenant_cursor;
                DEALLOCATE tenant_cursor;
                EXEC sys.sp_set_session_context @key = N'{TenantIsolationSql.SessionKey}', @value = NULL;
                """);

            migrationBuilder.DropTable(
                name: "TenantEmailSettings",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "ManualRetryCount",
                schema: "platform",
                table: "EmailMessages");
        }
    }
}
