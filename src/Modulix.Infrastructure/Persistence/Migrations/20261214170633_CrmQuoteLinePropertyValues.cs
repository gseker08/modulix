using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmQuoteLinePropertyValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "QuoteLinePropertyValues",
                schema: "crm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    QuoteLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PropertyKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    PropertyName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DataType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Value = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    OptionLabel = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteLinePropertyValues", x => x.Id);
                    table.UniqueConstraint("AK_QuoteLinePropertyValues_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_QuoteLinePropertyValues_QuoteLines_TenantId_QuoteLineId",
                        columns: x => new { x.TenantId, x.QuoteLineId },
                        principalSchema: "crm",
                        principalTable: "QuoteLines",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "UX_QuoteLinePropertyValues_Key",
                schema: "crm",
                table: "QuoteLinePropertyValues",
                columns: new[] { "TenantId", "QuoteLineId", "PropertyKey" },
                unique: true);

            TenantIsolationSql.AddTable(migrationBuilder, "crm", "QuoteLinePropertyValues");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "crm", "QuoteLinePropertyValues");

            migrationBuilder.DropTable(
                name: "QuoteLinePropertyValues",
                schema: "crm");
        }
    }
}
