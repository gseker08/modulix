using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomsModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Modül henüz tablosuz; şema ve GRANT init.sql ile aynı, mevcut veritabanları için burada da verilir.
            migrationBuilder.EnsureSchema(name: "customs");
            migrationBuilder.Sql(
                "IF DATABASE_PRINCIPAL_ID(N'modulix_app_role') IS NOT NULL GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::[customs] TO [modulix_app_role];");

            // Depo hakkı olan firmalar ve Depo'lu planlar Gümrük hakkını da alır.
            migrationBuilder.Sql(CustomsEntitlementSql.CopyFromWarehouse);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DELETE FROM [platform].[ModuleEntitlements] WHERE [ModuleKey] = N'customs'; DELETE FROM [platform].[PlanModules] WHERE [ModuleKey] = N'customs';");
        }
    }
}
