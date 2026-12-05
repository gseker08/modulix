using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarketingFinancialsPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Kampanya bütçesi ve maliyeti hassas alan oldu (marketing.financials.read, 5 Aralık 2026 kullanıcı kararı): kampanyaları gören
            // mevcut roller bütçeyi görmeye devam eder; kısıtlama yönetici rol ekranından yapılır. Yalnız veri; şema değişmez, tekrar çalıştırmak güvenlidir.
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("marketing.financials.read", "marketing.campaigns.read"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Geri alma yok: eklenen izin önceki sürümde bilinmeyen bir anahtardır ve zararsızdır; elle verilmiş izinleri ayırt etmek mümkün değildir.
        }
    }
}
