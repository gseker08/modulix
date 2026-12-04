using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Platform;

/// <summary>
/// Firma bölüm lisansı istisnası yönetimi (ADR-0062 dilim 2). Tamamen katalog tabanlıdır (modüle özel kod yok). Platform tabloları RLS dışıdır:
/// her sorgu açık <c>TenantId</c> süzgeci taşır. Yazma, hedef firmanın bağlamında açılan kapsamda tek <c>SaveChanges</c> ile yapılır; böylece
/// platform denetimi, firma denetimi ve istisna aynı işlemde yazılır. Hiçbir kayıt silinmez (eski istisna geri alınır).
/// </summary>
internal sealed class FeatureLicenseAdministration(
    ModulixDbContext db,
    ModuleCatalog catalog,
    ITenantScopeFactory tenantScopes,
    TimeProvider time) : IFeatureLicenseAdministration
{
    public async Task<TenantFeatureLicenseOverview> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await EnsureTenantAsync(tenantId, cancellationToken);
        var (planKey, planName, excluded, hasSubscription) = await LoadPlanAsync(tenantId, cancellationToken);
        var overrides = await db.TenantFeatureOverrides.AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.RevokedAt == null)
            .ToListAsync(cancellationToken);

        var planOnly = FeatureLicenseRules.ResolveUnlicensed(catalog, excluded, hasSubscription, new Dictionary<string, bool>());
        var effective = FeatureLicenseRules.ResolveUnlicensed(
            catalog, excluded, hasSubscription, overrides.ToDictionary(o => o.FeatureKey, o => o.Allow, StringComparer.Ordinal));
        return new TenantFeatureLicenseOverview(
            planKey,
            planName,
            [.. catalog.Features.Select(f =>
            {
                var current = overrides.FirstOrDefault(o => o.FeatureKey == f.Feature.Key);
                return new TenantFeatureLicenseInfo(
                    f.Feature.Key, f.ModuleKey, f.Feature.DisplayName, !planOnly.Contains(f.Feature.Key),
                    current?.Allow, current?.Reason, current?.CreatedAt, !effective.Contains(f.Feature.Key));
            })]);
    }

    public async Task SetAsync(Guid tenantId, string featureKey, bool allow, string reason, Guid actingUserId, CancellationToken cancellationToken)
    {
        var trimmedReason = TenantFeatureOverride.NormalizeReason(reason, "İstisna için gerekçe zorunludur.");
        var key = RequireFeature(featureKey);
        var tenant = await EnsureTenantAsync(tenantId, cancellationToken);
        var now = time.GetUtcNow();

        await using var scope = tenantScopes.Create(new TenantContext(tenantId, actingUserId, Guid.Empty));
        var tenantDb = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var (_, _, excluded, hasSubscription) = await LoadPlanAsync(tenantDb, tenantId, cancellationToken);
        var active = await tenantDb.TenantFeatureOverrides.Where(o => o.TenantId == tenantId && o.RevokedAt == null).ToListAsync(cancellationToken);

        var before = active.ToDictionary(o => o.FeatureKey, o => o.Allow, StringComparer.Ordinal);
        var after = new Dictionary<string, bool>(before, StringComparer.Ordinal) { [key] = allow };
        if (FindViolation(excluded, hasSubscription, before, after) is { } violation)
        {
            throw new ArgumentException(FeatureLicenseRules.Describe(violation), "featureKey");
        }

        var previous = active.FirstOrDefault(o => o.FeatureKey == key);
        previous?.Revoke(now, trimmedReason);

        var details = new JsonObject
        {
            ["feature"] = key,
            ["allow"] = allow,
            ["previousAllow"] = previous is null ? null : previous.Allow,
        };
        WriteAudits(scope.ServiceProvider, tenantDb, tenant, actingUserId, PlatformAuditActions.FeatureLicenseSet, trimmedReason, details, key, previous?.Allow, allow);

        // Eski istisnanın kapanışı yenisinin eklenişinden önce yazılır (filtreli benzersiz indeks aynı anda iki geçerli kayda izin vermez);
        // ikisi ve denetim kayıtları tek işlemdedir.
        await SaveAsync(
            tenantDb,
            async () =>
            {
                if (previous is not null)
                {
                    await tenantDb.SaveChangesAsync(cancellationToken);
                }

                tenantDb.TenantFeatureOverrides.Add(new TenantFeatureOverride(tenantId, key, allow, trimmedReason, now));
                await tenantDb.SaveChangesAsync(cancellationToken);
            },
            cancellationToken);
    }

    public async Task RevokeAsync(Guid tenantId, string featureKey, string reason, Guid actingUserId, CancellationToken cancellationToken)
    {
        var trimmedReason = TenantFeatureOverride.NormalizeReason(reason, "İstisnayı geri almak için gerekçe zorunludur.");
        var key = RequireFeature(featureKey);
        var tenant = await EnsureTenantAsync(tenantId, cancellationToken);
        var now = time.GetUtcNow();

        await using var scope = tenantScopes.Create(new TenantContext(tenantId, actingUserId, Guid.Empty));
        var tenantDb = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var (_, _, excluded, hasSubscription) = await LoadPlanAsync(tenantDb, tenantId, cancellationToken);
        var active = await tenantDb.TenantFeatureOverrides.Where(o => o.TenantId == tenantId && o.RevokedAt == null).ToListAsync(cancellationToken);
        var current = active.FirstOrDefault(o => o.FeatureKey == key)
            ?? throw new UserAdministrationException(UserAdministrationError.Conflict, "Geri alınacak geçerli istisna yok.");

        var before = active.ToDictionary(o => o.FeatureKey, o => o.Allow, StringComparer.Ordinal);
        var after = new Dictionary<string, bool>(before, StringComparer.Ordinal);
        after.Remove(key);
        if (FindViolation(excluded, hasSubscription, before, after) is { } violation)
        {
            throw new UserAdministrationException(UserAdministrationError.Conflict, FeatureLicenseRules.Describe(violation));
        }

        current.Revoke(now, trimmedReason);
        var details = new JsonObject { ["feature"] = key, ["allow"] = current.Allow };
        WriteAudits(scope.ServiceProvider, tenantDb, tenant, actingUserId, PlatformAuditActions.FeatureLicenseRevoked, trimmedReason, details, key, current.Allow, null);
        await SaveAsync(tenantDb, () => tenantDb.SaveChangesAsync(cancellationToken), cancellationToken);
    }

    // İstisna sonrası doğrudan lisanssız küme tutarlı olmalı; önceden var olan tutarsızlık yeni değişikliği engellemez.
    private FeatureLicenseViolation? FindViolation(
        IReadOnlySet<string> excluded, bool hasSubscription, IReadOnlyDictionary<string, bool> before, IReadOnlyDictionary<string, bool> after)
    {
        var directBefore = FeatureLicenseRules.DirectUnlicensed(catalog, excluded, hasSubscription, before);
        var directAfter = FeatureLicenseRules.DirectUnlicensed(catalog, excluded, hasSubscription, after);
        return FeatureLicenseRules.FindViolation(catalog, directAfter, FeatureLicenseRules.ViolatingFeatures(catalog, directBefore));
    }

    private string RequireFeature(string? featureKey)
    {
        var key = (featureKey ?? string.Empty).Trim();
        return catalog.FindFeature(key) is null
            ? throw new ArgumentException($"Tanımlı olmayan bölüm: {key}.", "featureKey")
            : key;
    }

    private Task<(string? PlanKey, string? PlanName, IReadOnlySet<string> Excluded, bool HasSubscription)> LoadPlanAsync(
        Guid tenantId, CancellationToken cancellationToken) => LoadPlanAsync(db, tenantId, cancellationToken);

    // Geçerli (kapanmamış) abonelik yoksa kısıt yoktur; süresi geçmiş ama kapanmamış abonelikte plan dışlaması sürer.
    private static async Task<(string? PlanKey, string? PlanName, IReadOnlySet<string> Excluded, bool HasSubscription)> LoadPlanAsync(
        ModulixDbContext context, Guid tenantId, CancellationToken cancellationToken)
    {
        var subscription = await (
            from s in context.TenantSubscriptions.AsNoTracking()
            where s.TenantId == tenantId && s.EndedAt == null
            join p in context.Plans.AsNoTracking() on s.PlanId equals p.Id
            select new { p.Key, p.Name, Excluded = p.ExcludedFeatures.Select(f => f.FeatureKey).ToList() })
            .FirstOrDefaultAsync(cancellationToken);
        return subscription is null
            ? (null, null, new HashSet<string>(StringComparer.Ordinal), false)
            : (subscription.Key, subscription.Name, subscription.Excluded.ToHashSet(StringComparer.Ordinal), true);
    }

    private async Task<Tenant> EnsureTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId, cancellationToken)
        ?? throw new UserAdministrationException(UserAdministrationError.NotFound, "Firma bulunamadı.");

    private static void WriteAudits(
        IServiceProvider services, ModulixDbContext tenantDb, Tenant tenant, Guid actingUserId, string action, string reason,
        JsonObject details, string featureKey, bool? beforeAllow, bool? afterAllow)
    {
        var trace = Activity.Current?.TraceId.ToString();
        tenantDb.PlatformAuditLog.Add(new PlatformAuditEntry(actingUserId, action, tenant.Id, reason, details.ToJsonString(), trace));
        services.GetRequiredService<IAuditWriter>().Add(new AuditEntry(
            tenant.Id,
            actingUserId,
            PlatformAdministration.TenantEntityKey,
            tenant.Id,
            AuditAction.Updated,
            RecordDiff.Compute(
                new JsonObject { ["featureLicense:" + featureKey] = beforeAllow is { } b ? JsonValue.Create(b) : null },
                new JsonObject { ["featureLicense:" + featureKey] = afterAllow is { } a ? JsonValue.Create(a) : null }),
            ExecutionSource.Api,
            trace));
    }

    // Eşzamanlı ikinci istisna filtreli benzersiz indekse çarpar: çakışma (409) olarak bildirilir.
    private static async Task SaveAsync(ModulixDbContext tenantDb, Func<Task> write, CancellationToken cancellationToken)
    {
        try
        {
            await using var transaction = await tenantDb.Database.BeginTransactionAsync(cancellationToken);
            await write();
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new UserAdministrationException(UserAdministrationError.Conflict, "Bu bölüm için istisna aynı anda değiştirildi; yeniden deneyin.");
        }
    }
}
