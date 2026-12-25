using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Platform;

/// <summary>
/// Migration bağlantısı (modulix_migrator, şema değiştirebilir) yalnızca komut satırı komutlarına gerekir; web sunucusuna
/// verilmez (en az yetki).
/// </summary>
public static class MigrationsConnectionCheck
{
    /// <summary>Bağlantıyı isteyen komut için: verilmemişse (boş dahil) komut hiçbir iş yapmadan hata verir.</summary>
    public static string Require(IConfiguration configuration) =>
        configuration.GetConnectionString(PersistenceSetup.MigrationsConnectionName) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException(ModulixDatabaseOptions.MissingMigrationsConnectionMessage);

    /// <summary>Web sunucusu açılışı: Development dışında bağlantı verilmişse uyarı yazar. Bağlantı cümlesi günlüğe yazılmaz.</summary>
    public static void WarnIfExposed(bool isDevelopment, ModulixDatabaseOptions database, ILogger logger)
    {
        if (!isDevelopment && database.HasMigrationsConnection)
        {
            logger.LogWarning(
                "ConnectionStrings:ModulixMigrations web sunucusuna verilmiş. Bu yüksek yetkili hesap sunucuya gerekmez; " +
                "yalnızca komut satırı komutlarına verin.");
        }
    }
}
