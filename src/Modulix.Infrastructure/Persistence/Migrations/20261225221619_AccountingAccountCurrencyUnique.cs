using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountingAccountCurrencyUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Kesintisiz geçiş: önce yeni (daha gevşek) dizin kurulur, sonra eskisi kaldırılır; tekillik hiçbir an boşta kalmaz.
            migrationBuilder.CreateIndex(
                name: "UX_Accounts_PartyCurrency",
                schema: "accounting",
                table: "Accounts",
                columns: new[] { "TenantId", "CompanyId", "PartyId", "Currency" },
                unique: true);

            migrationBuilder.DropIndex(
                name: "UX_Accounts_Party",
                schema: "accounting",
                table: "Accounts");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Bir firmanın aynı şirkette iki para biriminde carisi açıldıysa eski dizin kurulamaz ve geri alma başarısız olur;
            // önce fazla cariler elle birleştirilmeli ya da kaldırılmalıdır.
            migrationBuilder.CreateIndex(
                name: "UX_Accounts_Party",
                schema: "accounting",
                table: "Accounts",
                columns: new[] { "TenantId", "CompanyId", "PartyId" },
                unique: true);

            migrationBuilder.DropIndex(
                name: "UX_Accounts_PartyCurrency",
                schema: "accounting",
                table: "Accounts");
        }
    }
}
