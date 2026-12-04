using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Modules;

/// <summary>
/// Modül bölümü çözümleyicisi (ADR-0062): etkin hak = modül açık VE lisans izin veriyor VE firma kapatmamış. Lisans (dilim 2) platform
/// tablolarından gelir: geçerli firma istisnası > planın dışlaması (geçerli abonelik varsa) > izinli (<see cref="FeatureLicenseRules"/>); lisanssız
/// bölüm kapalı bölümlere katılır, böylece menü, izin, uç nokta, lookup, otomasyon ve işler ek kod olmadan uyar. Modülün açık/salt okunur
/// olması <c>ICurrentAccess</c> ve lisans adımında zaten önceliklidir. Tenant oturumdan gelir; tercih firma ayarından
/// (<c>modül.features.disabled</c>) ve lisans platform tablolarından (açık TenantId süzgeciyle; bu tablolar RLS dışıdır) istek başına bir kez
/// okunur (scoped), yazan istek bittiğinde önbellek de biter. Ayar okunamayacak kadar bozuksa hiçbir bölüm kapalı sayılmaz. Doğrudan veritabanını okur
/// (<c>ITenantSettings</c> kayıt boru hattına, o da <c>ICurrentAccess</c>'e bağlı olduğundan döngü olurdu).
/// </summary>
internal sealed class FeatureAccess(ModulixDbContext db, ModuleCatalog catalog, ITenantContextAccessor tenantAccessor) : IFeatureAccess
{
    private IReadOnlySet<string>? closed;
    private Guid? closedTenant;
    private IReadOnlySet<string>? closedPermissions;
    private IReadOnlySet<string>? unlicensed;
    private Guid? unlicensedTenant;

    public async Task<IReadOnlySet<string>> UnlicensedFeaturesAsync(CancellationToken cancellationToken)
    {
        // Tenant yokken sonuç saklanmaz; saklanan sonuç yalnızca kendi tenant'ı için geçerlidir.
        var tenantId = tenantAccessor.Current?.TenantId;
        if (tenantId is null)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        if (unlicensed is not null && unlicensedTenant == tenantId)
        {
            return unlicensed;
        }

        if (!catalog.Features.Any())
        {
            return unlicensed = new HashSet<string>(StringComparer.Ordinal);
        }

        var tenant = tenantId.Value;
        var subscription = await db.TenantSubscriptions.AsNoTracking()
            .Where(s => s.TenantId == tenant && s.EndedAt == null)
            .Select(s => new { Excluded = db.Set<PlanFeature>().Where(f => f.PlanId == s.PlanId).Select(f => f.FeatureKey).ToList() })
            .FirstOrDefaultAsync(cancellationToken);
        var overrides = await db.TenantFeatureOverrides.AsNoTracking()
            .Where(o => o.TenantId == tenant && o.RevokedAt == null)
            .Select(o => new { o.FeatureKey, o.Allow })
            .ToListAsync(cancellationToken);

        unlicensedTenant = tenant;
        closed = null;
        closedPermissions = null;
        return unlicensed = FeatureLicenseRules.ResolveUnlicensed(
            catalog,
            subscription is null ? new HashSet<string>(StringComparer.Ordinal) : subscription.Excluded.ToHashSet(StringComparer.Ordinal),
            subscription is not null,
            overrides.ToDictionary(o => o.FeatureKey, o => o.Allow, StringComparer.Ordinal));
    }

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

        // Lisanssız bölümler de kapalı sayılır; firma tercihi (yukarıdaki küme) olduğu gibi korunur, yalnızca sonuç birleştirilir.
        result.UnionWith(await UnlicensedFeaturesAsync(cancellationToken));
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
