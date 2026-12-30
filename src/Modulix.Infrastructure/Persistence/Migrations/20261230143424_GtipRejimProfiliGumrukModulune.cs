using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modulix.Infrastructure.Persistence.Migrations
{
    // Tablo işlemi yoktur (ADR-0085 adım B2): GTİP ve rejim profili entity ad alanları değişti; yalnız model görüntüsü güncellenir.
    public partial class GtipRejimProfiliGumrukModulune : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
