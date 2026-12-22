using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmEmailBcc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailBccAddresses",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TokenHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    TokenHint = table.Column<string>(type: "varchar(8)", unicode: false, maxLength: 8, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailBccAddresses", x => x.Id);
                    table.UniqueConstraint("AK_EmailBccAddresses_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "EmailBccMessages",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    FromAddress = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    BodyText = table.Column<string>(type: "nvarchar(max)", maxLength: 20000, nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RecipientsJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AuthState = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailBccMessages", x => x.Id);
                    table.UniqueConstraint("AK_EmailBccMessages_TenantId_Id", x => new { x.TenantId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "EmailBccLinks",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ContactId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailBccLinks", x => x.Id);
                    table.UniqueConstraint("AK_EmailBccLinks_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_EmailBccLinks_EmailBccMessages_TenantId_MessageId",
                        columns: x => new { x.TenantId, x.MessageId },
                        principalSchema: "crm",
                        principalTable: "EmailBccMessages",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_EmailBccAddresses_ActiveUser",
                schema: "crm",
                table: "EmailBccAddresses",
                columns: new[] { "TenantId", "UserId" },
                unique: true,
                filter: "[RevokedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "UX_EmailBccAddresses_Token",
                schema: "crm",
                table: "EmailBccAddresses",
                columns: new[] { "TenantId", "TokenHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailBccLinks_Company",
                schema: "crm",
                table: "EmailBccLinks",
                columns: new[] { "TenantId", "CompanyId", "MessageId" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailBccLinks_Contact",
                schema: "crm",
                table: "EmailBccLinks",
                columns: new[] { "TenantId", "ContactId", "MessageId" });

            migrationBuilder.CreateIndex(
                name: "UX_EmailBccLinks_Target",
                schema: "crm",
                table: "EmailBccLinks",
                columns: new[] { "TenantId", "MessageId", "CompanyId", "ContactId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailBccMessages_UserStatus",
                schema: "crm",
                table: "EmailBccMessages",
                columns: new[] { "TenantId", "UserId", "Status", "ExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "UX_EmailBccMessages_UserMessage",
                schema: "crm",
                table: "EmailBccMessages",
                columns: new[] { "TenantId", "UserId", "MessageId" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "EmailBccAddresses");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "EmailBccMessages");
            TenantIsolationSql.AddTable(migrationBuilder, "crm", "EmailBccLinks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "EmailBccLinks");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "EmailBccMessages");
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "EmailBccAddresses");

            migrationBuilder.DropTable(
                name: "EmailBccAddresses",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "EmailBccLinks",
                schema: "crm");

            migrationBuilder.DropTable(
                name: "EmailBccMessages",
                schema: "crm");
        }
    }
}
