using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Currency;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;
using Modulix.Modules.Crm.Reporting;

namespace Modulix.Modules.Crm.Segmentation;

/// <summary>Sınıflandırma işinin son hesap bilgisi.</summary>
internal sealed record CustomerClassRun(DateTimeOffset At, int SkippedCount);

/// <summary>
/// Sınıflandırma işinin yazma yuvası: <see cref="IsJob"/> açıkken otomatik yöntemin alan kilidi aşılır ve ayar satırı ayar izni yerine
/// firma yazma izniyle güncellenir. Yalnız iş kodu açar; genel uçlardan erişilemez. Kapsamlıdır.
/// </summary>
internal sealed class CustomerClassWriteSlot
{
    public bool IsJob { get; set; }

    /// <summary>Doluysa ayar güncellemesi yalnız son hesap bilgisini yazar.</summary>
    public CustomerClassRun? Run { get; set; }
}

/// <summary>
/// Otomatik müşteri sınıfı: dönem içinde kazanılan fırsatların cirosundan sınıfı hesaplar ve yalnız değişen firmayı kayıt boru hattından,
/// sistem adına günceller (denetim kaydı ve <c>RecordUpdated</c> olayı her zamanki gibi). Saatte bir döner; tenant saat diliminde bugün
/// henüz hesaplanmadıysa çalışır (ayar kaydedilince son hesap anı boşalır). Yöntem elle ya da fırsatlar bölümü kapalıysa hiçbir şey yazmaz.
/// </summary>
internal sealed class CustomerClassificationJob(
    SegmentationReader reader, IExchangeRateReader rates, ITenantSettingReader settings, ITenantClock clock, IRecordPipeline pipeline,
    CustomerClassWriteSlot slot, IFeatureAccess? features = null) : IModuleJob
{
    /// <summary>İşin anahtarı: yapılandırma (<c>Jobs:crm.customer-classification</c>), ölçüm adı ve kilit bu ada bağlıdır.</summary>
    public const string JobKey = "crm.customer-classification";

    /// <summary>İşin sistem kimliği (<see cref="CustomerClassificationJobAnchor"/> aboneliği).</summary>
    public const string Identity = "crm.customer-classification";

    /// <summary>Bir turda güncellenen en çok firma sayısı (<c>Jobs:crm.customer-classification:BatchSize</c>); kalanlar sonraki turlara kalır.</summary>
    public const int BatchSize = 500;

    /// <summary>Firmanın (tenant) para birimi.</summary>
    public static async Task<string> CurrencyAsync(ITenantSettingReader settings, CancellationToken cancellationToken) =>
        await settings.GetValueAsync(RegionalSettingKeys.Currency, cancellationToken) is { Length: 3 } code
            ? code.ToUpperInvariant()
            : RegionalSettingKeys.DefaultCurrency;

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        var state = await reader.ReadAsync(cancellationToken);
        if (state.Id is not { } policyId || !state.Automatic
            || (features is not null && !await features.IsFeatureOpenAsync(CrmModule.Features.Opportunities, cancellationToken)))
        {
            return ModuleJobResult.Nothing;
        }

        TenantDay day = await clock.GetAsync(cancellationToken);
        if (state.LastRunAt is { } last && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(last, day.Zone).DateTime) >= day.Today)
        {
            return ModuleJobResult.Nothing;
        }

        // Ayar kaydedilirken denetlenir; yine de bozuk bir küme ile bütün firmaların sınıfı silinmesin.
        if (SegmentationRecordStore.Check(state.Classes, state.PricingField, state.ClassMethod) is not null)
        {
            return new ModuleJobResult("Müşteri sınıfı kuralı geçersiz; sınıflar hesaplanmadı.") { IsWarning = true };
        }

        var (turnover, skipped, unrated) = await TurnoverAsync(state.PeriodMonths, day.Today, cancellationToken);
        var companies = await reader.CompanyClassesAsync(cancellationToken);
        var targets = CustomerClassCalculator.Calculate(
            [.. companies.Select(c => c.Id)], turnover, state.Classes, state.ClassMethod, state.UnclassifiedMode);

        // Kazanımlarından biri kur bulunamadığı için toplama girmeyen firmanın cirosu eksiktir: mevcut sınıfı korunur.
        int kept = companies.Count(c => unrated.Contains(c.Id));
        int batchSize = context.PositiveInt("BatchSize", BatchSize);
        int updated = 0;
        int failed = 0;
        bool more = false;
        bool stampFailed = false;
        slot.IsJob = true;
        try
        {
            // Güncellenemeyen firma partiden yer tutmaz: sınır başarılı yazım sayısıdır, böylece kalanlar her zaman sıraya gelir.
            foreach (var company in companies.Where(c => !unrated.Contains(c.Id) && c.CustomerClass != targets[c.Id]))
            {
                if (updated == batchSize)
                {
                    more = true;
                    break;
                }

                var values = new JsonObject { ["customerClass"] = targets[company.Id] };
                var result = await pipeline.UpdateAsync(new RecordCommand(CrmModule.Entities.Company, company.Id, values), cancellationToken);
                if (result.IsSuccess)
                {
                    updated++;
                }
                else
                {
                    failed++;
                }
            }

            if (!more)
            {
                // Sürüm: tur sırasında ayar değiştiyse yazım çakışır, son hesap anı boş kalır ve sonraki tur yeni kuralla hesaplar.
                slot.Run = new CustomerClassRun(day.UtcNow, skipped);
                var stamped = await pipeline.UpdateAsync(
                    new RecordCommand(CrmModule.Entities.SegmentationPolicy, policyId, new JsonObject(), state.Version), cancellationToken);
                // Sürüm çakışması beklenir; başka hata son hesap anının hiç yazılamadığını gösterir.
                stampFailed = !stamped.IsSuccess && stamped.Error!.Code != RecordErrorCode.Conflict;
            }
        }
        finally
        {
            slot.Run = null;
            slot.IsJob = false;
        }

        string? summary = updated + failed + skipped > 0 || stampFailed
            ? string.Create(CultureInfo.InvariantCulture,
                $"{updated} firmanın sınıfı güncellendi, {failed} firma güncellenemedi, {skipped} fırsat kur bulunamadığı için atlandı, {kept} firmanın sınıfı bu yüzden korundu.")
            : null;
        if (stampFailed)
        {
            summary += " Son hesap zamanı kaydedilemedi.";
        }
        return new ModuleJobResult(summary, new CustomerClassificationJobRun(updated, failed, skipped, kept))
        {
            HasMoreWork = more,
            IsWarning = failed > 0 || stampFailed,
            ProcessedCount = updated,
        };
    }

    // Ciro: dönem içinde gerçek kapanış günü olan Kazanıldı fırsatlar, raporlardaki gibi kazanım günü kuruyla. Kuru olmayan toplam dışıdır.
    private async Task<(Dictionary<Guid, decimal> Turnover, int Skipped, HashSet<Guid> Unrated)> TurnoverAsync(int months, DateOnly today, CancellationToken cancellationToken)
    {
        var won = await reader.WonSalesAsync(today.AddMonths(-months).AddDays(1), today, cancellationToken);
        string currency = await CurrencyAsync(settings, cancellationToken);
        RateBook book = await RateBook.LoadAsync(rates, cancellationToken);

        Dictionary<Guid, decimal> turnover = [];
        HashSet<Guid> unrated = [];
        int skipped = 0;
        foreach (var o in won)
        {
            if (o.Amount is not { } amount)
            {
                continue;
            }

            if (book.Convert(amount, o.Currency, currency, o.ClosedOn).Converted is not { } converted)
            {
                skipped++;
                unrated.Add(o.CompanyId);
                continue;
            }

            turnover[o.CompanyId] = turnover.GetValueOrDefault(o.CompanyId) + converted;
        }

        // Ters kurdan gelen küsurat eşitliği ve eşiği bozmasın: toplam kuruşa yuvarlanır.
        return (turnover.ToDictionary(p => p.Key, p => decimal.Round(p.Value, 2)), skipped, unrated);
    }
}

/// <summary>Tur özeti: güncellenen ve güncellenemeyen firma, kuru bulunamayan fırsat ve bu yüzden sınıfı korunan firma sayısı.</summary>
public sealed record CustomerClassificationJobRun(int Updated, int Failed, int Skipped, int Kept);

/// <summary>"crm.customer-classification" kimliğinin izin çapası: olay işlemez, yalnızca zamanlanmış işin izinlerini tanımlar.</summary>
internal sealed class CustomerClassificationJobAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
