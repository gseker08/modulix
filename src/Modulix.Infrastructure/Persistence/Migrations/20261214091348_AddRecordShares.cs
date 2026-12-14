using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRecordShares : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordShares",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EntityKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    RecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TargetKind = table.Column<int>(type: "int", nullable: false),
                    TargetMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TargetTeamId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Rights = table.Column<int>(type: "int", nullable: false),
                    GrantedByMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordShares", x => x.Id);
                    table.CheckConstraint("CK_RecordShares_Target", "([TargetMembershipId] IS NOT NULL AND [TargetTeamId] IS NULL) OR ([TargetMembershipId] IS NULL AND [TargetTeamId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_RecordShares_Memberships_TenantId_TargetMembershipId",
                        columns: x => new { x.TenantId, x.TargetMembershipId },
                        principalSchema: "platform",
                        principalTable: "Memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RecordShares_Teams_TenantId_TargetTeamId",
                        columns: x => new { x.TenantId, x.TargetTeamId },
                        principalSchema: "core",
                        principalTable: "Teams",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecordShares_TenantId_TargetMembershipId_EntityKey",
                schema: "core",
                table: "RecordShares",
                columns: new[] { "TenantId", "TargetMembershipId", "EntityKey" });

            migrationBuilder.CreateIndex(
                name: "IX_RecordShares_TenantId_TargetTeamId_EntityKey",
                schema: "core",
                table: "RecordShares",
                columns: new[] { "TenantId", "TargetTeamId", "EntityKey" });

            migrationBuilder.CreateIndex(
                name: "UX_RecordShares_Member",
                schema: "core",
                table: "RecordShares",
                columns: new[] { "TenantId", "EntityKey", "RecordId", "TargetMembershipId" },
                unique: true,
                filter: "[TargetMembershipId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_RecordShares_Team",
                schema: "core",
                table: "RecordShares",
                columns: new[] { "TenantId", "EntityKey", "RecordId", "TargetTeamId" },
                unique: true,
                filter: "[TargetTeamId] IS NOT NULL");

            TenantIsolationSql.AddTable(migrationBuilder, "core", "RecordShares");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "RecordShares");
            migrationBuilder.DropTable(
                name: "RecordShares",
                schema: "core");
        }
    }
}
