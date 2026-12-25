namespace Modulix.Infrastructure.Persistence;

/// <summary>
/// Tek paylaşımlı veritabanının (ADR-0002, ADR-0020) iki bağlantısı: uygulama (<c>modulix_app</c>, yalnızca veri) ve
/// migration (<c>modulix_migrator</c>, şema değiştirir). Uygulama süreci veri erişimi için yalnızca ilkini kullanır;
/// ikincisi isteğe bağlıdır ve yalnızca komut satırı komutları (migrate, tenant-export, tenant-delete, audit-archive) ister;
/// web sunucusu onsuz açılır (en az yetki). Tenant başına bağlantı veya veritabanı yoktur; izolasyon satır düzeyindedir.
/// </summary>
public sealed class ModulixDatabaseOptions(string appConnectionString, string? migrationsConnectionString)
{
    /// <summary>Migration bağlantısı verilmemişken gösterilen ileti; bağlantı cümlesi ya da şifre içermez.</summary>
    public const string MissingMigrationsConnectionMessage =
        "ConnectionStrings:ModulixMigrations verilmemiş. Bu bağlantıyı migrate, tenant-export, tenant-delete ve audit-archive " +
        "komutları ister; yalnızca komutu çalıştırırken verin (compose'da: docker compose run --rm api-cli <komut>).";

    public string AppConnectionString { get; } = !string.IsNullOrWhiteSpace(appConnectionString)
        ? appConnectionString
        : throw new ArgumentException("Uygulama bağlantısı boş olamaz.", nameof(appConnectionString));

    /// <summary>Migration bağlantısı verilmiş mi; boş ya da yalnız boşluk verilmemiş sayılır.</summary>
    public bool HasMigrationsConnection => !string.IsNullOrWhiteSpace(migrationsConnectionString);

    /// <summary>Verilmemişse <see cref="InvalidOperationException"/> fırlatır (<see cref="MissingMigrationsConnectionMessage"/>).</summary>
    public string MigrationsConnectionString => HasMigrationsConnection
        ? migrationsConnectionString!
        : throw new InvalidOperationException(MissingMigrationsConnectionMessage);
}
