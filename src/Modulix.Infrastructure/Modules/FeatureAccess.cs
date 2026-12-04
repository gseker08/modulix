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

    public async Task<IReadOnlySet<string>> UnlicensedFeaturesAsync(CancellationToken cancellationToken)
    {
        // Tenant yokken sonuç saklanmaz; saklanan sonuç yalnızca kendi tenant'ı için geçerlidir.
        if (tenantAccessor.Current is null)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        await LoadAsync(cancellationToken);
        return unlicensed!;
    }

    public async Task<IReadOnlySet<string>> ClosedFeaturesAsync(CancellationToken cancellationToken)
    {
        // Tenant yokken hiçbir şey okunmaz ve saklanmaz (fail-open olmasın; kapsamsız yolda tercih ve lisans yoktur).
        if (tenantAccessor.Current is null)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        await LoadAsync(cancellationToken);
        return closed!;
    }

    /// <summary>
    /// Firma tercihi ve lisans verisini tek sorgu turunda okur (istek başına sorgu bütçesi, ADR-0048): firma ayarı, geçerli abonelik işareti,
    /// planın dışladığı bölümler ve geçerli istisnalar tek <c>UNION ALL</c> ile gelir. Ham SQL olduğundan her parça tenant'ı açıkça süzer
    /// (platform tabloları RLS dışıdır). Katalogda bölüm yoksa hiç sorgu atılmaz.
    /// </summary>
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        Guid tenant = tenantAccessor.Current!.TenantId;
        if (closed is not null && closedTenant == tenant)
        {
            return;
        }

        var preference = new HashSet<string>(StringComparer.Ordinal);
        var planExcluded = new HashSet<string>(StringComparer.Ordinal);
        var overrides = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool hasSubscription = false;
        if (catalog.Features.Any())
        {
            List<FeatureRow> rows = await db.Database.SqlQuery<FeatureRow>($"""
                SELECT 0 AS [Kind], s.[Key] AS [Key], CAST(s.[Value] AS nvarchar(max)) AS [Value]
                FROM [core].[TenantSettings] AS s
                WHERE s.[TenantId] = {tenant} AND s.[CompanyId] IS NULL AND s.[Key] LIKE N'%.features.disabled'
                UNION ALL
                SELECT 1, N'', CAST(NULL AS nvarchar(max))
                FROM [platform].[TenantSubscriptions] AS t
                WHERE t.[TenantId] = {tenant} AND t.[EndedAt] IS NULL
                UNION ALL
                SELECT 2, p.[FeatureKey], CAST(NULL AS nvarchar(max))
                FROM [platform].[TenantSubscriptions] AS t
                JOIN [platform].[PlanFeatures] AS p ON p.[PlanId] = t.[PlanId]
                WHERE t.[TenantId] = {tenant} AND t.[EndedAt] IS NULL
                UNION ALL
                SELECT 3, o.[FeatureKey], CASE WHEN o.[Allow] = 1 THEN N'1' ELSE N'0' END
                FROM [platform].[TenantFeatureOverrides] AS o
                WHERE o.[TenantId] = {tenant} AND o.[RevokedAt] IS NULL
                """).ToListAsync(cancellationToken);
            foreach (FeatureRow row in rows)
            {
                switch (row.Kind)
                {
                    case 0:
                        AddPreference(preference, row.Key, row.Value);
                        break;
                    case 1:
                        hasSubscription = true;
                        break;
                    case 2:
                        planExcluded.Add(row.Key);
                        break;
                    case 3:
                        overrides[row.Key] = row.Value == "1";
                        break;
                }
            }
        }

        IReadOnlySet<string> license = FeatureLicenseRules.ResolveUnlicensed(catalog, planExcluded, hasSubscription, overrides);

        // Lisanssız bölümler de kapalı sayılır; firma tercihi olduğu gibi korunur, yalnızca sonuç birleştirilir.
        preference.UnionWith(license);
        unlicensed = license;
        closedTenant = tenant;
        closedPermissions = null;
        closed = preference;
    }

    private void AddPreference(HashSet<string> result, string settingKey, string? value)
    {
        var moduleKey = FeatureDependencyRules.ModuleOfSettingKey(settingKey);
        var declared = moduleKey is null ? [] : catalog.Find(moduleKey)?.OptionalFeatures ?? [];
        if (declared.Count == 0 || value is null)
        {
            return;
        }

        foreach (var key in FeatureDependencyRules.Parse(value).Where(k => declared.Any(f => f.Key == k)))
        {
            result.Add(key);
        }
    }

    private sealed record FeatureRow(int Kind, string Key, string? Value);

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
