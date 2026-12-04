using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Modules;

/// <summary>
/// Modül bölümü kapatma kuralı (ADR-0062; <see cref="ModuleDependencyRules"/> kalıbında): firmanın kapalı bölüm listesinin beyanlara
/// uyup uymadığını söyler. Bölüm tercihi yazan her yol bunu kullanır; kural başka yerde yazılmaz. Bozuk ya da boş değer "hiçbiri kapalı" demektir.
/// </summary>
public static class FeatureDependencyRules
{
    /// <summary>Modülün kapalı bölüm listesini tutan firma ayarının anahtarı (ör. "crm.features.disabled").</summary>
    public static string SettingKey(string moduleKey) => moduleKey + ".features.disabled";

    /// <summary>Ayar anahtarı bir modülün bölüm tercihiyse modül anahtarı, değilse <c>null</c>.</summary>
    public static string? ModuleOfSettingKey(string settingKey)
    {
        const string Suffix = ".features.disabled";
        return settingKey.EndsWith(Suffix, StringComparison.Ordinal) && settingKey.Length > Suffix.Length
            ? settingKey[..^Suffix.Length]
            : null;
    }

    /// <summary>Virgülle ayrılmış değeri anahtar kümesine çevirir; boşluk ve boş öğeler atılır.</summary>
    public static IReadOnlySet<string> Parse(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? new HashSet<string>(StringComparer.Ordinal)
            : value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Anahtar kümesini kaydedilecek değere çevirir (sıralı, tekrarsız).</summary>
    public static string Format(IEnumerable<string> closed) =>
        string.Join(',', closed.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    /// <summary>
    /// Kapalı bölüm listesi geçerliyse <c>null</c>; değilse ilk hata: modülün tanımlamadığı anahtar ya da açık kalan bir bölümün
    /// bağlı olduğu bölümü kapatma. <paramref name="unlicensed"/> (lisans katmanı, dilim 2) lisanssız bölümlerdir: bunlar zaten kapalı sayılır,
    /// yani bağımlıları lisanssızsa kapatma engellenmez ve tercihte yer alan lisanssız anahtar sessizce kabul edilir.
    /// </summary>
    public static ServerMessage? Validate(ModuleCatalog catalog, string moduleKey, string? value, IReadOnlySet<string>? unlicensed = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(moduleKey);
        var declared = catalog.Find(moduleKey)?.OptionalFeatures ?? [];
        var closed = Parse(value);

        // Kanonik olmayan değer (tekrar eden ya da sırasız anahtar, boşluk) kaydedilmez; arayüz her zaman sıralı ve tekil yazar.
        if (!string.IsNullOrWhiteSpace(value) && value != Format(closed))
        {
            return ServerMessages.Setting.Pattern;
        }

        foreach (var key in closed.Order(StringComparer.Ordinal))
        {
            if (declared.All(f => f.Key != key))
            {
                return ServerMessages.Setting.FeatureUnknown(key);
            }
        }

        foreach (var feature in declared.Where(f => !closed.Contains(f.Key) && unlicensed?.Contains(f.Key) != true))
        {
            foreach (var dependency in feature.DependsOn.Where(closed.Contains))
            {
                return ServerMessages.Setting.FeatureDependency(
                    feature.DisplayName, declared.Single(f => f.Key == dependency).DisplayName);
            }
        }

        return null;
    }
}
