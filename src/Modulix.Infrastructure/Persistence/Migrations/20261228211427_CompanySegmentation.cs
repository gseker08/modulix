using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompanySegmentation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CustomerGroup",
                schema: "crm",
                table: "Companies",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SalesChannel",
                schema: "crm",
                table: "Companies",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SizeBand",
                schema: "crm",
                table: "Companies",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CustomerGroup",
                schema: "crm",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SalesChannel",
                schema: "crm",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "SizeBand",
                schema: "crm",
                table: "Companies");
        }
    }
}
