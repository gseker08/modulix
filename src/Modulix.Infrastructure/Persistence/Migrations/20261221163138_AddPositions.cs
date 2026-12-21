using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Positions",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentPositionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Positions", x => x.Id);
                    table.UniqueConstraint("AK_Positions_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_Positions_NotSelfParent", "[ParentPositionId] <> [Id]");
                    table.ForeignKey(
                        name: "FK_Positions_Positions_TenantId_ParentPositionId",
                        columns: x => new { x.TenantId, x.ParentPositionId },
                        principalSchema: "core",
                        principalTable: "Positions",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MembershipPositions",
                schema: "core",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PositionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipPositions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MembershipPositions_Memberships_TenantId_MembershipId",
                        columns: x => new { x.TenantId, x.MembershipId },
                        principalSchema: "platform",
                        principalTable: "Memberships",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MembershipPositions_Positions_TenantId_PositionId",
                        columns: x => new { x.TenantId, x.PositionId },
                        principalSchema: "core",
                        principalTable: "Positions",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipPositions_TenantId_MembershipId",
                schema: "core",
                table: "MembershipPositions",
                columns: new[] { "TenantId", "MembershipId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MembershipPositions_TenantId_PositionId",
                schema: "core",
                table: "MembershipPositions",
                columns: new[] { "TenantId", "PositionId" });

            migrationBuilder.CreateIndex(
                name: "IX_Positions_TenantId_ParentPositionId_Name",
                schema: "core",
                table: "Positions",
                columns: new[] { "TenantId", "ParentPositionId", "Name" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "core", "Positions");
            TenantIsolationSql.AddTable(migrationBuilder, "core", "MembershipPositions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "MembershipPositions");
            TenantIsolationSql.RemoveTable(migrationBuilder, "core", "Positions");

            migrationBuilder.DropTable(
                name: "MembershipPositions",
                schema: "core");

            migrationBuilder.DropTable(
                name: "Positions",
                schema: "core");
        }
    }
}
