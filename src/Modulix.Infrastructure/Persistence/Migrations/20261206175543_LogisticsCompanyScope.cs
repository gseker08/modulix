using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LogisticsCompanyScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Sıra (ADR-0038 bölüm 16): boş sütun, tenant başına geri doldurma (varsayılan şirket), zorunlu + DEFAULT, indeks. DEFAULT yalnızca
            // sütunu bilmeyen eski sürüm kod içindir (tek veritabanı, kesintisiz geçiş); sonraki sürümün migration'ında kaldırılır.
            // Migration tek transaction'da çalışır: sütun eklenirken alınan şema kilidi commit'e kadar tutulur, arada eski kod satır ekleyemez.
            // Fonksiyonu uygulama rolü şema düzeyindeki EXECUTE yetkisiyle çağırır (docker/sqlserver/init.sql).
            migrationBuilder.Sql(LogisticsCompanyBackfillSql.CreateDefaultCompanyFunction);

            foreach (string table in LogisticsCompanyBackfillSql.Tables)
            {
                migrationBuilder.AddColumn<Guid>(
                    name: "CompanyId",
                    schema: "logistics",
                    table: table,
                    type: "uniqueidentifier",
                    nullable: true);
            }

            migrationBuilder.Sql(LogisticsCompanyBackfillSql.AllTenants);

            foreach (string table in LogisticsCompanyBackfillSql.Tables)
            {
                // Geri doldurulamayan (tenant'ı olmayan) satır kalırsa burada durur.
                migrationBuilder.AlterColumn<Guid>(
                    name: "CompanyId",
                    schema: "logistics",
                    table: table,
                    type: "uniqueidentifier",
                    nullable: false,
                    defaultValueSql: LogisticsCompanyBackfillSql.DefaultCompanyFunction + "()",
                    oldClrType: typeof(Guid),
                    oldType: "uniqueidentifier",
                    oldNullable: true);
            }

            migrationBuilder.CreateIndex(
                name: "IX_TripStops_Company",
                schema: "logistics",
                table: "TripStops",
                columns: new[] { "TenantId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Trips_Company",
                schema: "logistics",
                table: "Trips",
                columns: new[] { "TenantId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_TripExpenses_Company",
                schema: "logistics",
                table: "TripExpenses",
                columns: new[] { "TenantId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_TransportRequests_Company",
                schema: "logistics",
                table: "TransportRequests",
                columns: new[] { "TenantId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_Company",
                schema: "logistics",
                table: "Shipments",
                columns: new[] { "TenantId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryProofs_Company",
                schema: "logistics",
                table: "DeliveryProofs",
                columns: new[] { "TenantId", "CompanyId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TripStops_Company",
                schema: "logistics",
                table: "TripStops");

            migrationBuilder.DropIndex(
                name: "IX_Trips_Company",
                schema: "logistics",
                table: "Trips");

            migrationBuilder.DropIndex(
                name: "IX_TripExpenses_Company",
                schema: "logistics",
                table: "TripExpenses");

            migrationBuilder.DropIndex(
                name: "IX_TransportRequests_Company",
                schema: "logistics",
                table: "TransportRequests");

            migrationBuilder.DropIndex(
                name: "IX_Shipments_Company",
                schema: "logistics",
                table: "Shipments");

            migrationBuilder.DropIndex(
                name: "IX_DeliveryProofs_Company",
                schema: "logistics",
                table: "DeliveryProofs");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "TripStops");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "TripExpenses");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "TransportRequests");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                schema: "logistics",
                table: "DeliveryProofs");

            migrationBuilder.Sql(LogisticsCompanyBackfillSql.DropDefaultCompanyFunction);
        }
    }
}
