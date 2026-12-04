using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Modules;

/// <summary>Lisanslı kalan bir bölümün bağlı olduğu bölüm lisanssızsa oluşan tutarsızlık (ADR-0062).</summary>
public sealed record FeatureLicenseViolation(ModuleFeature Feature, ModuleFeature Dependency);

/// <summary>
/// Modül bölümü lisans kuralı (ADR-0062 dilim 2; <see cref="FeatureDependencyRules"/> kalıbında, saf ve katalog tabanlı):
/// lisanssız bölümü çözer ve lisans yazan her yolun bağımlılık tutarlılığını denetler. Kural başka yerde yazılmaz.
/// </summary>
public static class FeatureLicenseRules
{
    /// <summary>
    /// Lisanssız bölüm anahtarları: geçerli firma istisnası (Allow ise lisanslı, Deny ise lisanssız) > planın dışlaması
    /// (yalnızca geçerli abonelik varsa) > izinli. Sonra bağımlılığı lisanssız olan bölüm de lisanssız sayılır (zincir dahil).
    /// Katalogda olmayan anahtar yok sayılır.
    /// </summary>
    public static IReadOnlySet<string> ResolveUnlicensed(
        ModuleCatalog catalog,
        IReadOnlySet<string> planExcluded,
        bool hasSubscription,
        IReadOnlyDictionary<string, bool> overrides)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(planExcluded);
        ArgumentNullException.ThrowIfNull(overrides);

        return Propagate(catalog, DirectUnlicensed(catalog, planExcluded, hasSubscription, overrides));
    }

    /// <summary>Bağımlılık yayılımı uygulanmamış lisanssız küme: istisna (Deny) ya da (abonelik varsa) planın dışlaması.</summary>
    public static HashSet<string> DirectUnlicensed(
        ModuleCatalog catalog,
        IReadOnlySet<string> planExcluded,
        bool hasSubscription,
        IReadOnlyDictionary<string, bool> overrides)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, feature) in catalog.Features)
        {
            var unlicensed = overrides.TryGetValue(feature.Key, out var allow)
                ? !allow
                : hasSubscription && planExcluded.Contains(feature.Key);
            if (unlicensed)
            {
                result.Add(feature.Key);
            }
        }

        return result;
    }

    /// <summary>Doğrudan lisanssız kümeyi bağımlılık zinciri boyunca genişletir (sabit nokta).</summary>
    public static HashSet<string> Propagate(ModuleCatalog catalog, IEnumerable<string> directUnlicensed)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var result = new HashSet<string>(directUnlicensed, StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var (_, feature) in catalog.Features)
            {
                if (!result.Contains(feature.Key) && feature.DependsOn.Any(result.Contains))
                {
                    result.Add(feature.Key);
                    changed = true;
                }
            }
        }
        while (changed);

        return result;
    }

    /// <summary>
    /// Doğrudan lisanssız kümede, bağımlılığı lisanssızken kendisi lisanslı kalan ilk bölüm; yoksa <c>null</c>.
    /// <paramref name="ignore"/> önceden var olan ihlallerdir (yeni değişikliği engellemez).
    /// </summary>
    public static FeatureLicenseViolation? FindViolation(
        ModuleCatalog catalog, IReadOnlySet<string> directUnlicensed, IReadOnlySet<string>? ignore = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(directUnlicensed);
        foreach (var (moduleKey, feature) in catalog.Features)
        {
            if (directUnlicensed.Contains(feature.Key) || ignore?.Contains(feature.Key) == true)
            {
                continue;
            }

            foreach (var dependency in feature.DependsOn.Where(directUnlicensed.Contains))
            {
                return new FeatureLicenseViolation(feature, catalog.FindFeature(dependency)!.Value.Feature);
            }
        }

        return null;
    }

    /// <summary>
    /// Doğrudan lisanssız kümedeki ihlal anahtarları (önceden var olanı <see cref="FindViolation"/>'a <c>ignore</c> olarak vermek için).
    /// </summary>
    public static IReadOnlySet<string> ViolatingFeatures(ModuleCatalog catalog, IReadOnlySet<string> directUnlicensed)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Features
            .Where(f => !directUnlicensed.Contains(f.Feature.Key) && f.Feature.DependsOn.Any(directUnlicensed.Contains))
            .Select(f => f.Feature.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>İhlali kullanıcıya dönecek hata iletisine çevirir.</summary>
    public static string Describe(FeatureLicenseViolation violation) =>
        $"'{violation.Feature.DisplayName}' bölümü lisanslıyken bağlı olduğu '{violation.Dependency.DisplayName}' bölümü lisans dışı bırakılamaz.";
}
