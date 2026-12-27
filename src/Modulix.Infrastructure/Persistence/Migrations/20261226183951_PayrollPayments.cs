using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayrollPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PaymentRevision",
                schema: "hr",
                table: "PayrollPeriods",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "PayrollPayments",
                schema: "hr",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaidOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Method = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    PeopleCount = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    CancelReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollPayments", x => x.Id);
                    table.UniqueConstraint("AK_PayrollPayments_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_PayrollPayments_Method", "[Method] IN ('bank','cash')");
                    table.CheckConstraint("CK_PayrollPayments_Status", "[Status] IN ('active','cancelled')");
                    table.ForeignKey(
                        name: "FK_PayrollPayments_PayrollPeriods_TenantId_PeriodId",
                        columns: x => new { x.TenantId, x.PeriodId },
                        principalSchema: "hr",
                        principalTable: "PayrollPeriods",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PayrollPaymentLines",
                schema: "hr",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayrollLineId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CustomFields = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayrollPaymentLines", x => x.Id);
                    table.UniqueConstraint("AK_PayrollPaymentLines_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_PayrollPaymentLines_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_PayrollPaymentLines_PayrollLines_TenantId_PayrollLineId",
                        columns: x => new { x.TenantId, x.PayrollLineId },
                        principalSchema: "hr",
                        principalTable: "PayrollLines",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayrollPaymentLines_PayrollPayments_TenantId_PaymentId",
                        columns: x => new { x.TenantId, x.PaymentId },
                        principalSchema: "hr",
                        principalTable: "PayrollPayments",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollPaymentLines_Period",
                schema: "hr",
                table: "PayrollPaymentLines",
                columns: new[] { "TenantId", "PeriodId" });

            migrationBuilder.CreateIndex(
                name: "IX_PayrollPaymentLines_TenantId_PayrollLineId",
                schema: "hr",
                table: "PayrollPaymentLines",
                columns: new[] { "TenantId", "PayrollLineId" });

            migrationBuilder.CreateIndex(
                name: "UX_PayrollPaymentLines_PaymentLine",
                schema: "hr",
                table: "PayrollPaymentLines",
                columns: new[] { "TenantId", "PaymentId", "PayrollLineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayrollPayments_Period",
                schema: "hr",
                table: "PayrollPayments",
                columns: new[] { "TenantId", "PeriodId", "Status" });

            TenantIsolationSql.AddTable(migrationBuilder, "hr", "PayrollPayments");
            TenantIsolationSql.AddTable(migrationBuilder, "hr", "PayrollPaymentLines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            TenantIsolationSql.RemoveTable(migrationBuilder, "hr", "PayrollPaymentLines");
            TenantIsolationSql.RemoveTable(migrationBuilder, "hr", "PayrollPayments");

            migrationBuilder.DropTable(
                name: "PayrollPaymentLines",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "PayrollPayments",
                schema: "hr");

            migrationBuilder.DropColumn(
                name: "PaymentRevision",
                schema: "hr",
                table: "PayrollPeriods");
        }
    }
}
