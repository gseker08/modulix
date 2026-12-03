using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmQuoteDiscountPercent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPercent",
                schema: "crm",
                table: "Quotes",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                computedColumnSql: "CAST(CASE WHEN [ListTotal] <= 0 OR [DiscountTotal] <= 0 THEN 0 WHEN [DiscountTotal] >= [ListTotal] THEN 100 ELSE ROUND([DiscountTotal] * 100 / [ListTotal], 2) END AS decimal(5, 2))",
                stored: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                schema: "crm",
                table: "Quotes");
        }
    }
}
