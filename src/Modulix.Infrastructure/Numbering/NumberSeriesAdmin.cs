using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Numbering;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Numbering;
using Modulix.Core.Records;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Infrastructure.Numbering;

/// <summary>
/// Belge serilerinin firma yönetimi (ADR-0049 dilim 2a). Yapılandırma <see cref="NumberSeriesSetting"/>'e yazılır; numaralama servisi her numarada
/// okur. Sayacı ileri alma tek SQL ifadesiyle ve yalnızca ileriye yapılır (aynı anda verilen numarayla yarışmaz). Her değişiklik denetim kaydına girer.
/// </summary>
internal sealed class NumberSeriesAdmin(
    ModulixDbContext db, ModuleCatalog modules, ITenantContextAccessor tenantAccessor, ITenantClock clock, IAuditWriter audit, TimeProvider time,
    Modulix.Core.Contracts.Authorization.ICurrentAccess access, Modulix.Core.Contracts.Modules.IFeatureAccess features) : INumberSeriesAdmin
{
    public async Task<IReadOnlyList<NumberSeriesView>> ListAsync(CancellationToken cancellationToken)
    {
        int year = (await clock.GetAsync(cancellationToken)).Today.Year;
        Dictionary<string, NumberSeriesSetting> settings = await db.NumberSeriesSettings.AsNoTracking().ToDictionaryAsync(s => s.SeriesKey, StringComparer.Ordinal, cancellationToken);
        List<NumberCounter> counters = await db.NumberCounters.AsNoTracking().ToListAsync(cancellationToken);
        List<CompanyRef> companies = await CompaniesAsync(cancellationToken);
        List<NumberSeriesView> views = [];
        foreach ((string moduleKey, NumberSeriesDefinition series) in modules.NumberSeries)
        {
            // Firmada açık olmayan modülün serisi listelenmez ve yönetilemez.
            // Kapalı bölümün (ADR-0062) serisi de listelenmez (seri anahtarı kayıt türüyle aynıdır, ör. teklif).
            if (await access.IsModuleEnabledAsync(moduleKey, cancellationToken) && await features.IsEntityOpenAsync(series.Key, cancellationToken))
            {
                views.Add(View(moduleKey, series, settings.GetValueOrDefault(series.Key), counters, companies, year));
            }
        }

        return views;
    }

    public async Task<NumberSeriesView?> ConfigureAsync(
        string seriesKey, string? prefix, int digits, NumberSeriesReset reset, long expectedVersion, CancellationToken cancellationToken)
    {
        if (await FindAsync(seriesKey, cancellationToken) is not { } found)
        {
            return null;
        }

        TenantContext tenant = RequireTenant();
        NumberSeriesSetting setting = await LoadAsync(seriesKey, expectedVersion, tenant, cancellationToken);
        JsonObject before = Snapshot(found.Series, setting);
        try
        {
            setting.Configure(found.Series, prefix, digits, reset, tenant.UserId, time.GetUtcNow());
        }
        catch (ArgumentException ex)
        {
            throw new NumberSeriesException(
                NumberSeriesError.InvalidConfiguration, ex.Message,
                NumberSeriesDefinition.PrefixMaxLength, NumberSeriesDefinition.MinDigits, NumberSeriesDefinition.MaxDigits);
        }

        AddAudit(tenant, setting, before, Snapshot(found.Series, setting));
        await SaveAsync(cancellationToken);
        return await ViewAsync(found.ModuleKey, found.Series, setting, cancellationToken);
    }

    public async Task<NumberSeriesView?> AdvanceAsync(string seriesKey, long nextValue, long expectedVersion, Guid? companyId, CancellationToken cancellationToken)
    {
        if (await FindAsync(seriesKey, cancellationToken) is not { } found)
        {
            return null;
        }

        TenantContext tenant = RequireTenant();
        NumberSeriesSetting setting = await LoadAsync(seriesKey, expectedVersion, tenant, cancellationToken);
        NumberSeriesDefinition series = setting.Apply(found.Series);
        // Şirket başına seride sayaç şirket başınadır; hangi şirketinki olduğu istekle gelir ve tenant'ın şirketleri arasında aranır.
        CompanyRef? company = null;
        if (series.PerCompany)
        {
            if (companyId is not { } id || id == Guid.Empty)
            {
                throw new NumberSeriesException(NumberSeriesError.CompanyRequired, "Şirket başına seride sayacı ileri alınacak şirket seçilmelidir.");
            }

            // Başka tenant'ın şirketi de "bulunamadı" sayılır (süzgeç ve RLS); varlığı belli edilmez.
            company = await db.Companies.AsNoTracking().Where(c => c.Id == id).Select(c => new CompanyRef(c.Id, c.Name)).SingleOrDefaultAsync(cancellationToken)
                ?? throw new NumberSeriesException(NumberSeriesError.CompanyNotFound, "Şirket bulunamadı.");
        }
        else if (companyId is not null)
        {
            throw new NumberSeriesException(NumberSeriesError.CompanyNotAllowed, "Bu seride sayaç ortaktır; şirket seçilmez.");
        }

        Guid counterCompany = company?.Id ?? Guid.Empty;

        int year = (await clock.GetAsync(cancellationToken)).Today.Year;
        int period = series.PeriodOf(year);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        NumberCounter? counter = await db.NumberCounters.AsNoTracking()
            .SingleOrDefaultAsync(c => c.SeriesKey == seriesKey && c.CompanyId == counterCompany && c.Period == period, cancellationToken);
        if (counter is null)
        {
            throw new NumberSeriesException(NumberSeriesError.NoNumberYet, "Bu dönemde henüz numara verilmedi; ilk belge açıldıktan sonra sayaç ileri alınabilir.");
        }

        // Yalnızca ileri: koşul ifadenin içinde, aynı anda verilen numara değeri geçmişse güncelleme olmaz.
        int updated = await db.NumberCounters
            .Where(c => c.SeriesKey == seriesKey && c.CompanyId == counterCompany && c.Period == period && c.LastValue < nextValue - 1)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastValue, nextValue - 1).SetProperty(c => c.UpdatedAt, time.GetUtcNow()), cancellationToken);
        if (updated == 0)
        {
            throw new NumberSeriesException(
                NumberSeriesError.OnlyForward, $"Sıradaki numara yalnızca ileri alınabilir; şu anki sıradaki sıra {counter.LastValue + 1}.", counter.LastValue + 1);
        }

        JsonObject before = new() { ["series"] = found.Series.DisplayName, ["nextNumber"] = series.Format(counter.LastValue + 1, year) };
        setting.Touch(tenant.UserId, time.GetUtcNow());
        JsonObject after = new() { ["series"] = found.Series.DisplayName, ["nextNumber"] = series.Format(nextValue, year) };
        if (company is not null)
        {
            // Yalnızca "sonra" görüntüsünde: fark hesabı değişmeyen alanı atar, hangi şirket olduğu denetim kaydında kalmalı.
            after["company"] = company.Name;
        }

        AddAudit(tenant, setting, before, after);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewAsync(found.ModuleKey, found.Series, setting, cancellationToken);
    }

    private async Task<(string ModuleKey, NumberSeriesDefinition Series)?> FindAsync(string seriesKey, CancellationToken cancellationToken)
    {
        foreach ((string ModuleKey, NumberSeriesDefinition Series) entry in modules.NumberSeries)
        {
            if (entry.Series.Key == seriesKey && await access.IsModuleEnabledAsync(entry.ModuleKey, cancellationToken)
                && await features.IsEntityOpenAsync(entry.Series.Key, cancellationToken))
            {
                return entry;
            }
        }

        return null;
    }

    private TenantContext RequireTenant() =>
        tenantAccessor.Current ?? throw new InvalidOperationException("Belge serisi tenant bağlamı olmadan yönetilemez.");

    // Firmanın ayar satırı; yoksa açılır (sürüm 0). Gönderilen sürüm satırınkiyle aynı olmalı.
    private async Task<NumberSeriesSetting> LoadAsync(string seriesKey, long expectedVersion, TenantContext tenant, CancellationToken cancellationToken)
    {
        NumberSeriesSetting? setting = await db.NumberSeriesSettings.SingleOrDefaultAsync(s => s.SeriesKey == seriesKey, cancellationToken);
        if ((setting?.Version ?? 0) != expectedVersion)
        {
            throw new NumberSeriesConflictException("Seri başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }

        if (setting is null)
        {
            setting = NumberSeriesSetting.Create(seriesKey, tenant.UserId, time.GetUtcNow());
            db.NumberSeriesSettings.Add(setting);
        }

        return setting;
    }

    private async Task<NumberSeriesView> ViewAsync(string moduleKey, NumberSeriesDefinition declared, NumberSeriesSetting setting, CancellationToken cancellationToken)
    {
        int year = (await clock.GetAsync(cancellationToken)).Today.Year;
        List<NumberCounter> counters = await db.NumberCounters.AsNoTracking().Where(c => c.SeriesKey == declared.Key).ToListAsync(cancellationToken);
        return View(moduleKey, declared, setting, counters, await CompaniesAsync(cancellationToken), year);
    }

    // Tenant'ın şirketleri (tenant süzgeci ve RLS uygulanır); varsayılan şirket başta.
    private async Task<List<CompanyRef>> CompaniesAsync(CancellationToken cancellationToken) =>
        await db.Companies.AsNoTracking().OrderByDescending(c => c.IsDefault).ThenBy(c => c.Name)
            .Select(c => new CompanyRef(c.Id, c.Name)).ToListAsync(cancellationToken);

    private static NumberSeriesView View(
        string moduleKey, NumberSeriesDefinition declared, NumberSeriesSetting? setting, List<NumberCounter> counters, List<CompanyRef> companies, int year)
    {
        NumberSeriesDefinition effective = setting?.Apply(declared) ?? declared;
        int period = effective.PeriodOf(year);
        // Şirket başına seride en ileri şirketin sayacı gösterilir.
        long last = counters.Where(c => c.SeriesKey == declared.Key && c.Period == period).Select(c => c.LastValue).DefaultIfEmpty(0).Max();
        List<NumberSeriesCompanyView>? perCompany = null;
        if (effective.PerCompany)
        {
            perCompany = [.. companies.Select(company =>
            {
                long value = counters.Where(c => c.SeriesKey == declared.Key && c.Period == period && c.CompanyId == company.Id)
                    .Select(c => c.LastValue).DefaultIfEmpty(0).Max();
                return new NumberSeriesCompanyView(company.Id, company.Name, value, effective.Format(value + 1, year));
            })];
        }

        return new NumberSeriesView(
            moduleKey, declared, effective, setting?.IsCustomized ?? false, year, last, effective.Format(last + 1, year), setting?.Version ?? 0, perCompany);
    }

    private sealed record CompanyRef(Guid Id, string Name);

    private static JsonObject Snapshot(NumberSeriesDefinition declared, NumberSeriesSetting setting)
    {
        NumberSeriesDefinition effective = setting.Apply(declared);
        return new JsonObject
        {
            ["series"] = declared.DisplayName,
            ["prefix"] = effective.Prefix,
            ["digits"] = effective.Digits,
            ["reset"] = effective.Reset.ToString(),
        };
    }

    private void AddAudit(TenantContext tenant, NumberSeriesSetting setting, JsonObject before, JsonObject after)
    {
        JsonObject changes = RecordDiff.Compute(before, after);
        if (changes.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(
            tenant.TenantId, tenant.UserId, CoreModule.AuditedEntityKeys.NumberSeries, setting.Id, AuditAction.Updated, changes,
            ExecutionSource.Api, Activity.Current?.TraceId.ToString()));
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Sürüm belirteci ya da aynı anda açılan ilk ayar satırı (seri başına tekil dizin).
            throw new NumberSeriesConflictException("Seri başkası tarafından değiştirildi; sayfayı yenileyip tekrar deneyin.");
        }
    }
}
