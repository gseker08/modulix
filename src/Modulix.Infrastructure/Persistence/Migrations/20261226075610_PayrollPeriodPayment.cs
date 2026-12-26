using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayrollPeriodPayment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "JournalRequestedAt",
                schema: "hr",
                table: "PayrollPeriods",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PaidOn",
                schema: "hr",
                table: "PayrollPeriods",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                schema: "hr",
                table: "PayrollPeriods",
                type: "varchar(10)",
                unicode: false,
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentUndoReason",
                schema: "hr",
                table: "PayrollPeriods",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "JournalRequestedAt",
                schema: "hr",
                table: "PayrollPeriods");

            migrationBuilder.DropColumn(
                name: "PaidOn",
                schema: "hr",
                table: "PayrollPeriods");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                schema: "hr",
                table: "PayrollPeriods");

            migrationBuilder.DropColumn(
                name: "PaymentUndoReason",
                schema: "hr",
                table: "PayrollPeriods");
        }
    }
}
