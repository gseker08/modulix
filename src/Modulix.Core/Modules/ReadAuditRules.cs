using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.SharedRecords;

namespace Modulix.Core.Modules;

/// <summary>
/// Okuma denetimi ayarının kuralı (ADR-0075): modül başına "<c>&lt;modül&gt;.audit.viewed</c>" ayarı, görüntülemesi kaydedilen kayıt
/// türlerinin virgülle ayrılmış listesidir; boş değer "kapalı" demektir. Ayarı yazan her yol bunu kullanır; katalogdan kalkmış
/// anahtar okumada yok sayılır, yazarken ayıklanır.
/// </summary>
public static class ReadAuditRules
{
    public const int ValueMaxLength = 4000;

    private const string Suffix = ".audit.viewed";

    public static string SettingKey(string moduleKey) => moduleKey + Suffix;

    /// <summary>Okuma denetimi ayar anahtarlarının soneki; sorgu süzgecinde kullanılır.</summary>
    public const string SettingKeySuffix = Suffix;

    /// <summary>
    /// Denetim ayarlarını (giriş kaydı ve okuma denetimi listeleri) yalnız ayar yöneticisi ve denetim okuru görür:
    /// hangi kayıt türlerinin izlendiği yetkisiz üyeye açılmaz (ADR-0075).
    /// </summary>
    public static async Task<bool> CanSeeAuditSettingsAsync(ICurrentAccess access, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        return await access.HasPermissionAsync(CoreModule.Permissions.ManageSettings, cancellationToken)
            || await access.HasPermissionAsync(CoreModule.Permissions.ReadAudit, cancellationToken);
    }

    /// <summary>Anahtar denetim ayarı mı (giriş kaydı ya da bir modülün okuma denetimi)?</summary>
    public static bool IsAuditSettingKey(string settingKey) =>
        settingKey == CoreModule.SettingKeys.AuditSignIns || ModuleOfSettingKey(settingKey) is not null;

    /// <summary>Ayar anahtarı bir modülün okuma denetimi ayarıysa modül anahtarı, değilse <c>null</c>.</summary>
    public static string? ModuleOfSettingKey(string settingKey) =>
        settingKey.EndsWith(Suffix, StringComparison.Ordinal) && settingKey.Length > Suffix.Length
            ? settingKey[..^Suffix.Length]
            : null;

    public static IReadOnlySet<string> Parse(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Modülün okuma denetimine girebilen kayıt türleri. Çekirdekte yalnız ortak ana veri (<see cref="SharedEntities.All"/>);
    /// rol, ayar, ekip gibi yönetim türleri girmez. Diğer modüllerde denetlenen her tür.
    /// </summary>
    public static IReadOnlyList<AuditedEntity> AuditableTypes(IModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.Key == CoreModule.ModuleKey
            ? [.. module.AuditedEntities.Where(e => SharedEntities.All.Contains(e.EntityKey))]
            : module.AuditedEntities;
    }

    /// <summary>
    /// Kaydedilecek kanonik değer (tanınan anahtarlar, sıralı, virgülle). Kayıtlı değerde de duran tanınmayan (katalogdan kalkmış)
    /// anahtar sessizce ayıklanır; kayıtlı değerde olmayan tanınmayan anahtar sonuçta kalır ve <see cref="Validate"/> onu reddeder.
    /// Anahtar kümesi değişmiyorsa kayıtlı değer aynen döner (değişiklik sayılmasın).
    /// </summary>
    public static string Canonicalize(ModuleCatalog catalog, string moduleKey, string? value, string? stored)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(moduleKey);
        var known = KnownKeys(catalog, moduleKey);
        var saved = Parse(stored);
        var kept = Parse(value).Where(k => known.Contains(k) || !saved.Contains(k)).Order(StringComparer.Ordinal).ToList();
        return saved.SetEquals(kept) ? stored ?? string.Empty : string.Join(',', kept);
    }

    /// <summary>Denetlenen kayıt türü olan modülün ayar tanımı; modül dosyaları bunu yazmaz, katalog üretir.</summary>
    public static SettingDefinition Definition(IModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return new(SettingKey(module.Key), $"{module.DisplayName} okuma denetimi", "Denetim", SettingType.Text)
        {
            Description = "Görüntülemesi denetim kaydına yazılan kayıt türleri (virgülle ayrılmış anahtarlar). Boşsa okuma kaydı yazılmaz.",
            MaxLength = ValueMaxLength,
        };
    }

    /// <summary>Listedeki her anahtar modülün denetlenen kayıt türüyse <c>null</c>; değilse ilk tanınmayan anahtarın hatası.</summary>
    public static ServerMessage? Validate(ModuleCatalog catalog, string moduleKey, string? value)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(moduleKey);
        var known = KnownKeys(catalog, moduleKey);
        foreach (var key in Parse(value).Order(StringComparer.Ordinal))
        {
            if (!known.Contains(key))
            {
                return ServerMessages.Setting.ReadAuditUnknownType(key);
            }
        }

        return null;
    }

    private static HashSet<string> KnownKeys(ModuleCatalog catalog, string moduleKey) =>
        catalog.Find(moduleKey) is { } module
            ? AuditableTypes(module).Select(e => e.EntityKey).ToHashSet(StringComparer.Ordinal)
            : [];
}
