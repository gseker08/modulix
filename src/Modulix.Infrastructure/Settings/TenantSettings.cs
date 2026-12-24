using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Settings;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Records;

namespace Modulix.Infrastructure.Settings;

internal sealed class TenantSettings(
    ModulixDbContext db,
    ModuleCatalog catalog,
    IModuleEntitlements entitlements,
    ITenantContextAccessor tenantAccessor,
    ICompanyContextAccessor companyAccessor,
    IRecordPipeline pipeline,
    Modulix.Core.Contracts.Modules.IFeatureAccess features) : ITenantSettings
{
    public async Task<IReadOnlyList<TenantSettingValue>> GetAsync(CancellationToken cancellationToken)
    {
        var enabled = await EnabledModulesAsync(cancellationToken);
        var activeCompanyId = companyAccessor.Current?.ActiveCompanyId;

        // Yalnızca tenant geneli (CompanyId boş) ya da aktif şirkete ait satırlar okunur; başka şirketin değeri sızmaz (ADR-0008).
        var rows = await db.TenantSettings.AsNoTracking()
            .Where(s => s.CompanyId == null || s.CompanyId == activeCompanyId)
            .ToListAsync(cancellationToken);
        var tenantWide = rows.Where(s => s.CompanyId == null).ToDictionary(s => s.Key, StringComparer.Ordinal);
        var perCompany = activeCompanyId is null
            ? new Dictionary<string, TenantSetting>(StringComparer.Ordinal)
            : rows.Where(s => s.CompanyId == activeCompanyId).ToDictionary(s => s.Key, StringComparer.Ordinal);

        return [.. catalog.Settings
            .Where(s => catalog.IsEnabled(s.ModuleKey, enabled))
            .Select(s =>
            {
                var stored = s.Definition.PerCompany ? perCompany : tenantWide;
                return stored.TryGetValue(s.Definition.Key, out var row)
                    ? new TenantSettingValue(s.ModuleKey, s.Definition, row.Value, row.Version)
                    : new TenantSettingValue(s.ModuleKey, s.Definition, s.Definition.DefaultValue, 0);
            })];
    }

    public async Task<string> GetValueAsync(string key, CancellationToken cancellationToken)
    {
        var definition = catalog.FindSetting(key)?.Definition ?? throw new ArgumentException("Tanımlı bir ayar değil.", nameof(key));
        var companyId = definition.PerCompany ? companyAccessor.Current?.ActiveCompanyId : null;
        return await db.TenantSettings.AsNoTracking()
            .Where(s => s.Key == key && s.CompanyId == companyId)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(cancellationToken) ?? definition.DefaultValue;
    }

    public async Task<RecordResult<IReadOnlyList<TenantSettingValue>>> SaveAsync(
        IReadOnlyDictionary<string, SettingWrite> values, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        var current = (await GetAsync(cancellationToken)).ToDictionary(s => s.Definition.Key, StringComparer.Ordinal);

        // Lisanssız bölüm (ADR-0062 dilim 2) kapalı sayılır: bağımlılık denetimi buna göre yapılır, tercihteki lisanssız anahtar sessizce kabul edilir.
        var unlicensed = await features.UnlicensedFeaturesAsync(cancellationToken);
        var errors = new List<RecordFieldError>();
        var writes = new Dictionary<string, SettingWrite>(values, StringComparer.Ordinal);
        foreach (var (key, requested) in values)
        {
            SettingWrite write = requested;
            if (!current.TryGetValue(key, out var setting))
            {
                throw new ArgumentException(
                    catalog.FindSetting(key) is null ? "Tanımlı bir ayar değil." : "Bu ayarın modülü bu firmada kapalı.", key);
            }

            // ADR-0075: okuma denetimi listesi kanonik yazılır; kayıtlı değerde duran kalkmış tür anahtarı ayıklanır.
            if (write?.Value is { } raw && ReadAuditRules.ModuleOfSettingKey(key) is { } listModule)
            {
                write = write with { Value = ReadAuditRules.Canonicalize(catalog, listModule, raw, setting.Value) };
                writes[key] = write;
            }

            if ((SettingRules.Validate(setting.Definition, write?.Value)
                    ?? (FeatureDependencyRules.ModuleOfSettingKey(key) is { } featureModule
                        ? FeatureDependencyRules.Validate(catalog, featureModule, write?.Value, unlicensed)
                        : null)
                    ?? (ReadAuditRules.ModuleOfSettingKey(key) is { } auditModule
                        ? ReadAuditRules.Validate(catalog, auditModule, write?.Value)
                        : null)) is { } error)
            {
                errors.Add(new RecordFieldError(key, error));
            }
        }

        if (errors.Count > 0)
        {
            return RecordResult<IReadOnlyList<TenantSettingValue>>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Setting.SaveFailed, errors);
        }

        // Okunduktan sonra başkası kaydettiyse hiçbir değer yazılmaz.
        if (writes.Any(v => current[v.Key].Version != v.Value.Version))
        {
            return RecordResult<IReadOnlyList<TenantSettingValue>>.Fail(
                RecordErrorCode.Conflict, "Ayarlar siz düzenlerken değişti. Güncel hallerini alıp tekrar deneyin.");
        }

        var changed = writes.Where(v => v.Value.Value != current[v.Key].Value).ToList();
        if (changed.Count == 0)
        {
            return RecordResult<IReadOnlyList<TenantSettingValue>>.Ok([.. current.Values]);
        }

        // Şirket başına ayarın mevcut satırı aktif şirkete, tenant geneli ayarınki CompanyId boş olana denk gelir (ADR-0008).
        var activeCompanyId = companyAccessor.Current?.ActiveCompanyId;
        var changedKeys = changed.Select(c => c.Key).ToList();
        var existing = await db.TenantSettings.AsNoTracking()
            .Where(s => changedKeys.Contains(s.Key))
            .Select(s => new { s.Key, s.CompanyId, s.Id })
            .ToListAsync(cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var (key, write) in changed)
        {
            var targetCompanyId = current[key].Definition.PerCompany ? activeCompanyId : null;
            var id = existing.FirstOrDefault(e => e.Key == key && e.CompanyId == targetCompanyId)?.Id;
            var result = id is { } existingId
                ? await pipeline.UpdateAsync(
                    new RecordCommand(TenantSettingRecordStore.Key, existingId, new JsonObject { ["value"] = write.Value }, write.Version), cancellationToken)
                : await pipeline.CreateAsync(
                    new RecordCommand(TenantSettingRecordStore.Key, null, new JsonObject { ["key"] = key, ["value"] = write.Value }), cancellationToken);
            if (!result.IsSuccess)
            {
                // İşlem geri alınır; yarım kalan değişiklikler izlenmesin.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                var error = result.Error!;
                return RecordResult<IReadOnlyList<TenantSettingValue>>.Fail(
                    error.Code,
                    error.Code == RecordErrorCode.Conflict ? "Ayarlar siz düzenlerken değişti. Güncel hallerini alıp tekrar deneyin." : error.Message,
                    error.FieldErrors?.Select(e => e with { Field = key }).ToList());
            }
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return RecordResult<IReadOnlyList<TenantSettingValue>>.Ok(await GetAsync(cancellationToken));
    }

    private async Task<IReadOnlySet<string>> EnabledModulesAsync(CancellationToken cancellationToken)
    {
        var tenant = tenantAccessor.Current ?? throw new InvalidOperationException("Aktif tenant olmadan ayar okunamaz.");
        return await entitlements.GetEnabledAsync(tenant.TenantId, cancellationToken);
    }
}
