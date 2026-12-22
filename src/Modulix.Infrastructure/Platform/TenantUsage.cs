using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Email;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Settings;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Email;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Platform;

/// <summary>
/// Firmanın kendi kullanım özeti. Tenant yalnızca oturum bağlamından alınır. Platform tabloları (üyelik, e-posta kuyruğu, abonelik,
/// limit istisnası, modül hakkı) RLS dışındadır: her sorgu açıkça TenantId ile süzülür ve gerekçe/not sütunları okunmaz.
/// </summary>
internal sealed class TenantUsage(
    ModulixDbContext db,
    ITenantContextAccessor tenantAccessor,
    ModuleCatalog catalog,
    IEntitlementResolver resolver,
    IModuleLicense license,
    ITenantSettings settings,
    ICurrentAccess access,
    IRecordPipeline pipeline,
    IRequestLanguage requestLanguage,
    ITextCatalog textCatalog,
    TimeProvider time) : ITenantUsage
{
    private Guid TenantId => tenantAccessor.Current?.TenantId
        ?? throw new InvalidOperationException("Kullanım özeti için aktif tenant gerekir.");

    public async Task<TenantUsageSummary> GetSummaryAsync(CancellationToken cancellationToken)
    {
        Guid tenantId = TenantId;
        UsagePlan? plan = await (
            from subscription in db.TenantSubscriptions.AsNoTracking()
            where subscription.TenantId == tenantId && subscription.EndedAt == null
            join p in db.Plans.AsNoTracking() on subscription.PlanId equals p.Id
            select new UsagePlan(p.Name, subscription.StartsAt, subscription.ValidUntil))
            .SingleOrDefaultAsync(cancellationToken);

        ResolvedLimit seats = await resolver.GetLimitAsync(tenantId, LimitKeys.Seats, cancellationToken);
        int usedSeats = await resolver.GetUsageAsync(tenantId, LimitKeys.Seats, cancellationToken);

        // Yalnızca kayda bağlı dosyalar (ekranda böyle etiketlenir).
        long storage = await db.StoredFiles.AsNoTracking().SumAsync(f => (long?)f.SizeBytes, cancellationToken) ?? 0;

        // "Bu ay" firmanın saat dilimindedir.
        TimeZoneInfo zone = RegionalTime.Find(await settings.GetValueAsync(CoreModule.SettingKeys.TimeZone, cancellationToken));
        DateTimeOffset local = RegionalTime.ToLocal(time.GetUtcNow(), zone);
        DateTimeOffset monthStart = RegionalTime.StartOfDay(new DateOnly(local.Year, local.Month, 1), zone);
        int emails = await db.EmailMessages.AsNoTracking()
            .CountAsync(e => e.TenantId == tenantId && e.Status == EmailStatus.Sent && e.SentAt >= monthStart, cancellationToken);

        int mailboxes = await db.InboundMailboxes.AsNoTracking().CountAsync(cancellationToken);
        int webhooks = await db.WebhookEndpoints.AsNoTracking().CountAsync(cancellationToken);
        int customFields = await db.CustomFields.AsNoTracking().CountAsync(f => f.ArchivedAt == null, cancellationToken);
        int rules = await db.AutomationRules.AsNoTracking().CountAsync(cancellationToken);

        int moduleCount = (await GetModulesAsync(cancellationToken)).Count;

        return new TenantUsageSummary(plan, moduleCount,
        [
            new UsageMetric(UsageMetricKeys.Seats, usedSeats, seats.Value),
            new UsageMetric(UsageMetricKeys.Storage, storage, null),
            new UsageMetric(UsageMetricKeys.EmailsThisMonth, emails, null),
            new UsageMetric(UsageMetricKeys.Mailboxes, mailboxes, InboundMailboxRules.MaxPerTenant),
            new UsageMetric(UsageMetricKeys.Webhooks, webhooks, WebhookRules.MaxEndpointsPerTenant),
            new UsageMetric(UsageMetricKeys.CustomFields, customFields, null),
            new UsageMetric(UsageMetricKeys.AutomationRules, rules, null),
        ]);
    }

    public async Task<IReadOnlyList<UsageModule>> GetModulesAsync(CancellationToken cancellationToken)
    {
        Guid tenantId = TenantId;
        IReadOnlyDictionary<string, ModuleLicenseInfo> licenses = await license.GetAsync(tenantId, cancellationToken);
        Dictionary<string, EntitlementSource> sources = await db.ModuleEntitlements.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.IsEnabled)
            .Select(e => new { e.ModuleKey, e.Source })
            .ToDictionaryAsync(e => e.ModuleKey, e => e.Source, StringComparer.Ordinal, cancellationToken);

        List<UsageModule> modules = [];
        foreach (string key in catalog.Modules.Select(m => m.Key).Where(k => !ModuleCatalog.IsAlwaysEnabled(k)))
        {
            if (licenses.TryGetValue(key, out ModuleLicenseInfo? info) && sources.TryGetValue(key, out EntitlementSource source))
            {
                modules.Add(new UsageModule(key, info.Phase, info.ValidUntil, info.GraceEndsAt, source));
            }
        }

        return modules;
    }

    public async Task<IReadOnlyList<UsageRecordCount>> GetRecordsAsync(CancellationToken cancellationToken)
    {
        List<UsageRecordCount> counts = [];
        IReadOnlyDictionary<string, string> bundle = textCatalog.Bundle(await requestLanguage.GetAsync(cancellationToken));
        foreach (var module in catalog.Modules)
        {
            if (module.OwnedRecords.Count == 0 || !await access.IsModuleEnabledAsync(module.Key, cancellationToken))
            {
                continue;
            }

            // Sırayla: boru hattı tek DbContext kullanır. Tür süzgeçleri korunur, sorumlu süzgeci eklenmez.
            foreach (OwnedRecordType type in module.OwnedRecords)
            {
                RecordQuery query = new(type.EntityKey, Page: 1, PageSize: 1, Filters: new Dictionary<string, string>(type.Filters ?? new Dictionary<string, string>()));
                var page = await pipeline.QueryAsync(query, cancellationToken);
                string label = MetadataTexts.Text(bundle, MetadataTexts.OwnedRecordKey(type.EntityKey), type.Label);
                counts.Add(new UsageRecordCount(type.EntityKey, module.Key, label, page.IsSuccess ? page.Value!.TotalCount : null));
            }
        }

        return counts;
    }
}
