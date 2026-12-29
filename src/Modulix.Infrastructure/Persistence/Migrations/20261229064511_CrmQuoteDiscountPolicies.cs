using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmQuoteDiscountPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DiscountPolicies",
                schema: "crm",
                table: "Quotes",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PolicyDiscountTotal",
                schema: "crm",
                table: "Quotes",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "PolicyDiscount",
                schema: "crm",
                table: "QuoteLines",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiscountPolicies",
                schema: "crm",
                table: "Quotes");

            migrationBuilder.DropColumn(
                name: "PolicyDiscountTotal",
                schema: "crm",
                table: "Quotes");

            migrationBuilder.DropColumn(
                name: "PolicyDiscount",
                schema: "crm",
                table: "QuoteLines");
        }
    }
}
