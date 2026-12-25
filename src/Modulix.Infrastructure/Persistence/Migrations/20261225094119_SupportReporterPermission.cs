using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SupportReporterPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Başvuran adı, e-postası ve telefonu hassas alan oldu (support.ticket-reporters.read): talepleri gören mevcut roller görmeye
            // devam eder; kısıtlama yönetici rol ekranından yapılır. Yalnız veri; şema değişmez, tekrar çalıştırmak güvenlidir.
            migrationBuilder.Sql(PermissionGrantSql.GrantWhereGranted("support.ticket-reporters.read", "support.tickets.read"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Geri alma yok: eklenen izin önceki sürümde bilinmeyen bir anahtardır ve zararsızdır; elle verilmiş izinleri ayırt etmek mümkün değildir.
        }
    }
}
