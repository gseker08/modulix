using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CrmDiscountPolicyCustomerGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoApply",
                schema: "crm",
                table: "DiscountPolicies",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CustomerGroup",
                schema: "crm",
                table: "DiscountPolicies",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AutoApply",
                schema: "crm",
                table: "DiscountPolicies");

            migrationBuilder.DropColumn(
                name: "CustomerGroup",
                schema: "crm",
                table: "DiscountPolicies");
        }
    }
}
