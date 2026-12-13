using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InboundMailboxes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InboundMailboxes",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    ImapHost = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ImapPort = table.Column<int>(type: "int", nullable: false),
                    Security = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    UserName = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    PasswordProtected = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TargetKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TargetOptions = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ResponsibleMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    TestedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TestedFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    TestOk = table.Column<bool>(type: "bit", nullable: false),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    AlertedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastSyncAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    LastErrorKind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    UidValidity = table.Column<long>(type: "bigint", nullable: true),
                    LastUid = table.Column<long>(type: "bigint", nullable: true),
                    ProcessedCount = table.Column<long>(type: "bigint", nullable: false),
                    SkippedCount = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InboundMailboxes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InboundMailboxes_Memberships_TenantId_ResponsibleMembershipId",
                        columns: x => new { x.TenantId, x.ResponsibleMembershipId },
                        principalSchema: "platform",
                        principalTable: "Memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InboundMailboxes_TenantId_Address_ImapHost",
                schema: "core",
                table: "InboundMailboxes",
                columns: new[] { "TenantId", "Address", "ImapHost" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InboundMailboxes_TenantId_ResponsibleMembershipId",
                schema: "core",
                table: "InboundMailboxes",
                columns: new[] { "TenantId", "ResponsibleMembershipId" });

            // Tenant tablosu Row-Level Security politikasına eklenir.
            TenantIsolationSql.AddTable(migrationBuilder, "core", "InboundMailboxes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "InboundMailboxes");
            migrationBuilder.DropTable(
                name: "InboundMailboxes",
                schema: "core");
        }
    }
}
