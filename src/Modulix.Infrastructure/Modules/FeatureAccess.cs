using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Modules;

/// <summary>
/// Modül bölümü çözümleyicisi (ADR-0062): etkin hak = modül açık VE lisans izin veriyor VE firma kapatmamış. Dilim 1'de her bölüm
/// lisanslı sayılır (lisans katmanı dilim 2'de eklenir); modülün açık/salt okunur olması <c>ICurrentAccess</c> ve lisans adımında zaten önceliklidir.
/// Tenant oturumdan gelir; tercih firma ayarından (<c>modül.features.disabled</c>) istek başına bir kez okunur (scoped), yazan istek
/// bittiğinde önbellek de biter. Ayar okunamayacak kadar bozuksa hiçbir bölüm kapalı sayılmaz. Doğrudan veritabanını okur
/// (<c>ITenantSettings</c> kayıt boru hattına, o da <c>ICurrentAccess</c>'e bağlı olduğundan döngü olurdu).
/// </summary>
internal sealed class FeatureAccess(ModulixDbContext db, ModuleCatalog catalog, ITenantContextAccessor tenantAccessor) : IFeatureAccess
{
    private IReadOnlySet<string>? closed;
    private Guid? closedTenant;
    private IReadOnlySet<string>? closedPermissions;

    public async Task<IReadOnlySet<string>> ClosedFeaturesAsync(CancellationToken cancellationToken)
    {
        // Tenant yokken sonuç saklanmaz (fail-open olmasın); saklanan sonuç yalnızca kendi tenant'ı için geçerlidir.
        if (closed is not null && closedTenant == tenantAccessor.Current?.TenantId)
        {
            return closed;
        }

        var result = new HashSet<string>(StringComparer.Ordinal);
        if (tenantAccessor.Current is not null)
        {
            var settingKeys = catalog.Modules.Where(m => m.OptionalFeatures.Count > 0).Select(m => FeatureDependencyRules.SettingKey(m.Key)).ToList();
            if (settingKeys.Count > 0)
            {
                var rows = await db.TenantSettings.AsNoTracking()
                    .Where(s => s.CompanyId == null && settingKeys.Contains(s.Key))
                    .Select(s => new { s.Key, s.Value })
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                {
                    var moduleKey = FeatureDependencyRules.ModuleOfSettingKey(row.Key);
                    var declared = moduleKey is null ? [] : catalog.Find(moduleKey)?.OptionalFeatures ?? [];
                    foreach (var key in FeatureDependencyRules.Parse(row.Value).Where(k => declared.Any(f => f.Key == k)))
                    {
                        result.Add(key);
                    }
                }
            }
        }

        if (tenantAccessor.Current is null)
        {
            return result;
        }

        closedTenant = tenantAccessor.Current.TenantId;
        closedPermissions = null;
        return closed = result;
    }

    public async Task<bool> IsEntityOpenAsync(string entityKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entityKey);
        return catalog.FeatureOfEntity(entityKey) is not { } feature || !(await ClosedFeaturesAsync(cancellationToken)).Contains(feature);
    }

    public async Task<bool> IsFeatureOpenAsync(string featureKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(featureKey);
        return !(await ClosedFeaturesAsync(cancellationToken)).Contains(featureKey);
    }

    public async Task<IReadOnlySet<string>> ClosedPermissionsAsync(CancellationToken cancellationToken)
    {
        var features = await ClosedFeaturesAsync(cancellationToken);
        if (closedPermissions is not null && closedTenant == tenantAccessor.Current?.TenantId)
        {
            return closedPermissions;
        }

        return closedPermissions = features.Count == 0
            ? new HashSet<string>(StringComparer.Ordinal)
            : catalog.Features.Where(f => features.Contains(f.Feature.Key)).SelectMany(f => f.Feature.Permissions).ToHashSet(StringComparer.Ordinal);
    }
}
