using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Modules;

/// <summary>Modül bölümü (<see cref="ModuleFeature"/>) beyanlarının açılış doğrulaması ve sorguları (ADR-0062).</summary>
public sealed partial class ModuleCatalog
{
    private readonly Dictionary<string, (string ModuleKey, ModuleFeature Feature)> features = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> featureOfEntity = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> featureOfPermission = new(StringComparer.Ordinal);

    /// <summary>Bütün bölümler, modül ve beyan sırasıyla.</summary>
    public IEnumerable<(string ModuleKey, ModuleFeature Feature)> Features =>
        Modules.SelectMany(m => m.OptionalFeatures.Select(f => (m.Key, f)));

    public (string ModuleKey, ModuleFeature Feature)? FindFeature(string featureKey) =>
        features.TryGetValue(featureKey, out var found) ? found : null;

    /// <summary>Kayıt türünün bağlı olduğu bölümün anahtarı; çekirdek (bölümsüz) tür için <c>null</c>.</summary>
    public string? FeatureOfEntity(string entityKey) => featureOfEntity.GetValueOrDefault(entityKey);

    /// <summary>İznin bağlı olduğu bölümün anahtarı; bölümsüz izin için <c>null</c>.</summary>
    public string? FeatureOfPermission(string permissionKey) => featureOfPermission.GetValueOrDefault(permissionKey);

    private void RegisterFeatures(IModule module)
    {
        var declared = module.OptionalFeatures;
        if (declared.Count == 0)
        {
            return;
        }

        if (!module.Settings.Any(s => s.Key == FeatureDependencyRules.SettingKey(module.Key)))
        {
            throw new InvalidOperationException(
                $"'{module.Key}' modülü bölüm beyan ediyor ama '{FeatureDependencyRules.SettingKey(module.Key)}' ayarını tanımlamıyor.");
        }

        foreach (var feature in declared)
        {
            if (!feature.Key.StartsWith(module.Key + ".", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(feature.DisplayName)
                || feature.Key.Contains(',', StringComparison.Ordinal) || feature.Key != feature.Key.Trim())
            {
                throw new InvalidOperationException($"Geçersiz bölüm anahtarı veya adı: '{feature.Key}' ({module.Key}). Biçim: '{module.Key}.ad'.");
            }

            if (!features.TryAdd(feature.Key, (module.Key, feature)))
            {
                throw new InvalidOperationException($"Bölüm iki kez tanımlı: '{feature.Key}'.");
            }

            if (feature.EntityKeys.Count == 0)
            {
                throw new InvalidOperationException($"'{feature.Key}' bölümünde kayıt türü yok.");
            }

            foreach (var entityKey in feature.EntityKeys)
            {
                if (!entityKey.StartsWith(module.Key + ".", StringComparison.Ordinal) || !featureOfEntity.TryAdd(entityKey, feature.Key))
                {
                    throw new InvalidOperationException($"'{feature.Key}' bölümünde geçersiz ya da başka bölümde de olan kayıt türü: '{entityKey}'.");
                }
            }

            foreach (var permission in feature.Permissions)
            {
                if (module.Permissions.All(p => p.Key != permission) || !featureOfPermission.TryAdd(permission, feature.Key))
                {
                    throw new InvalidOperationException($"'{feature.Key}' bölümünde modülün tanımlamadığı ya da başka bölümde de olan izin: '{permission}'.");
                }
            }
        }

        foreach (var feature in declared)
        {
            foreach (var dependency in feature.DependsOn)
            {
                if (dependency == feature.Key || declared.All(f => f.Key != dependency))
                {
                    throw new InvalidOperationException($"'{feature.Key}' bölümünün bağımlılığı geçersiz: '{dependency}'.");
                }
            }
        }

        foreach (var feature in declared)
        {
            RejectFeatureCycle(module, feature.Key, []);
        }
    }

    private static void RejectFeatureCycle(IModule module, string featureKey, List<string> path)
    {
        if (path.Contains(featureKey))
        {
            throw new InvalidOperationException($"Bölüm bağımlılıklarında döngü: {string.Join(" → ", path.Append(featureKey))}.");
        }

        path.Add(featureKey);
        foreach (var dependency in module.OptionalFeatures.Single(f => f.Key == featureKey).DependsOn)
        {
            RejectFeatureCycle(module, dependency, path);
        }

        path.RemoveAt(path.Count - 1);
    }
}
