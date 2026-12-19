using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMembershipManagers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MembershipManagers",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ManagerMembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipManagers", x => x.Id);
                    table.CheckConstraint("CK_MembershipManagers_NotSelf", "[MembershipId] <> [ManagerMembershipId]");
                    table.ForeignKey(
                        name: "FK_MembershipManagers_Memberships_TenantId_ManagerMembershipId",
                        columns: x => new { x.TenantId, x.ManagerMembershipId },
                        principalSchema: "platform",
                        principalTable: "Memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MembershipManagers_Memberships_TenantId_MembershipId",
                        columns: x => new { x.TenantId, x.MembershipId },
                        principalSchema: "platform",
                        principalTable: "Memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipManagers_TenantId_ManagerMembershipId",
                schema: "core",
                table: "MembershipManagers",
                columns: new[] { "TenantId", "ManagerMembershipId" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipManagers_TenantId_MembershipId",
                schema: "core",
                table: "MembershipManagers",
                columns: new[] { "TenantId", "MembershipId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "core", "MembershipManagers");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "MembershipManagers");
            migrationBuilder.DropTable(
                name: "MembershipManagers",
                schema: "core");
        }
    }
}
