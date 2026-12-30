using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WarehouseCapacity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "UnitVolumeM3",
                schema: "warehouse",
                table: "StockItems",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitWeightKg",
                schema: "warehouse",
                table: "StockItems",
                type: "decimal(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitsPerPallet",
                schema: "warehouse",
                table: "StockItems",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PalletCapacity",
                schema: "warehouse",
                table: "Locations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeCapacityM3",
                schema: "warehouse",
                table: "Locations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightCapacityKg",
                schema: "warehouse",
                table: "Locations",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EnforceCapacity",
                schema: "warehouse",
                table: "Facilities",
                type: "bit",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "UnitVolumeM3",
                schema: "warehouse",
                table: "StockItems");

            migrationBuilder.DropColumn(
                name: "UnitWeightKg",
                schema: "warehouse",
                table: "StockItems");

            migrationBuilder.DropColumn(
                name: "UnitsPerPallet",
                schema: "warehouse",
                table: "StockItems");

            migrationBuilder.DropColumn(
                name: "PalletCapacity",
                schema: "warehouse",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "VolumeCapacityM3",
                schema: "warehouse",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "WeightCapacityKg",
                schema: "warehouse",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "EnforceCapacity",
                schema: "warehouse",
                table: "Facilities");
        }
    }
}
