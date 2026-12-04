namespace Modulix.Core.Contracts.Modules;

/// <summary>
/// Modülün firma bazında kapatılabilen bir bölümü (ADR-0062). <see cref="Key"/> modül anahtarıyla başlar (ör. "crm.leads");
/// <see cref="EntityKeys"/> kapsadığı kayıt türleri, <see cref="Permissions"/> kapalıyken geçersiz sayılan modül izinleridir.
/// <see cref="DependsOn"/> bu bölümün çalışması için açık olması gereken diğer bölümlerdir (sert bağımlılık; kapalıysa bu bölüm açılamaz).
/// Çekirdek kayıt türleri (ör. firma, kişi) hiçbir bölüme yazılmaz ve kapatılamaz.
/// </summary>
public sealed record ModuleFeature(
    string Key,
    string DisplayName,
    IReadOnlyList<string> EntityKeys,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> DependsOn)
{
    /// <summary>Ayar ekranında bölümün altında gösterilen kısa açıklama.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// Firmanın bölüm tercihini (ADR-0062) çözer: etkin hak = modül açık VE lisans izin veriyor VE firma kapatmamış.
/// Aktif tenant oturumdan belirlenir; sonuç istek başına bir kez okunur. Kapalı bölümün verisi silinmez, yalnızca görünmez ve erişilemez olur.
/// </summary>
public interface IFeatureAccess
{
    /// <summary>Aktif firmada kapalı bölümlerin anahtarları (bozuk ya da boş ayar: hiçbiri).</summary>
    Task<IReadOnlySet<string>> ClosedFeaturesAsync(CancellationToken cancellationToken);

    /// <summary>Kayıt türü kapalı bir bölüme aitse <c>false</c>; hiçbir bölüme ait olmayan (çekirdek) tür her zaman açıktır.</summary>
    Task<bool> IsEntityOpenAsync(string entityKey, CancellationToken cancellationToken);

    /// <summary>Bölüm açık mı? Bilinmeyen anahtar açık sayılır.</summary>
    Task<bool> IsFeatureOpenAsync(string featureKey, CancellationToken cancellationToken);

    /// <summary>
    /// Platform lisansının (plan dışlaması ve firma istisnası) bu firmada izin vermediği bölümler (ADR-0062 dilim 2); bağımlılığı
    /// lisanssız olan da dahildir. <see cref="ClosedFeaturesAsync"/> bunları da içerir; firma ekranı ayırt etmek için kullanır.
    /// </summary>
    Task<IReadOnlySet<string>> UnlicensedFeaturesAsync(CancellationToken cancellationToken);

    /// <summary>Kapalı bölümlerin izinleri.</summary>
    Task<IReadOnlySet<string>> ClosedPermissionsAsync(CancellationToken cancellationToken);
}
