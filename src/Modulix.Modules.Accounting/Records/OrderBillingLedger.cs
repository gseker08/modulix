using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Faturalama defterinin saf hesapları (veritabanı gerekmez; birim testle denetlenir).</summary>
internal static class BillingMath
{
    /// <summary>Kalan faturalanabilir miktar: etkin miktar − faturalanan; sıfırın altına inmez.</summary>
    public static decimal Remaining(decimal effective, decimal billed) => Math.Max(0m, effective - billed);

    /// <summary>Yeni rezerv kalanı aşmıyor mu? Rezerv pozitif olmalıdır.</summary>
    public static bool Fits(decimal effective, decimal billed, decimal reserve) => reserve > 0m && reserve <= Remaining(effective, billed);

    /// <summary>Birim fiyat = vergisiz tutar / etkin miktar (4 ondalık, InvoiceLine.UnitPrice sınırı).</summary>
    public static decimal UnitPrice(decimal net, decimal effectiveQuantity) =>
        effectiveQuantity <= 0m ? 0m : decimal.Round(net / effectiveQuantity, 4, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Parçalı faturalanan sipariş kaleminin son diliminin birim fiyatı: dilimin neti, kalem netinden daha önce faturalanan netin düşülmesiyle
    /// bulunur; böylece dilimlerin toplamı kuruşu kuruşuna kalem netine eşit olur (4 ondalıkla tam karşılanamıyorsa en yakın değer). Yalnızca
    /// kalanın tamamı faturalanıyorsa ve aradaki fark yuvarlamayla açıklanabiliyorsa değer döner: önceki faturada fiyat elle değiştirilmişse fark
    /// son faturaya yüklenmez (null; olağan birim fiyat kullanılır). <c>Net</c> dilimin hedef netidir.
    /// </summary>
    public static (decimal UnitPrice, decimal Net)? FinalSlice(
        decimal lineNet, decimal lineQuantity, decimal quantity, IReadOnlyCollection<(decimal Quantity, decimal Net)> billed)
    {
        if (billed.Count == 0 || quantity <= 0m || billed.Sum(b => b.Quantity) + quantity != lineQuantity)
        {
            return null;
        }

        decimal target = lineNet - billed.Sum(b => b.Net);
        decimal expected = decimal.Round(quantity * UnitPrice(lineNet, lineQuantity), 2, MidpointRounding.AwayFromZero);

        // En büyük yuvarlama farkı: dilim başına yarım kuruş ve 4 ondalıklı birim fiyatın toplam miktardaki sapması.
        decimal tolerance = ((billed.Count + 1) * 0.005m) + (lineQuantity * 0.00005m);
        return target < 0m || Math.Abs(target - expected) > tolerance ? null : (UnitPrice(target, quantity), target);
    }

    /// <summary>Kalem başına miktar farkı (yeni − eski); sıfır olanlar yer almaz.</summary>
    public static Dictionary<Guid, decimal> Deltas(IReadOnlyDictionary<Guid, decimal> before, IReadOnlyDictionary<Guid, decimal> after)
    {
        Dictionary<Guid, decimal> result = [];
        foreach (Guid key in before.Keys.Union(after.Keys))
        {
            decimal delta = after.GetValueOrDefault(key) - before.GetValueOrDefault(key);
            if (delta != 0m)
            {
                result[key] = delta;
            }
        }

        return result;
    }

    /// <summary>
    /// Satıştan iade kesilince defterden düşülecek miktar: defter − hedef (hedef = iptal edilmemiş satış faturaları − kesilmiş iadeler).
    /// Hedefe göre hareket edildiği için defterden düşülmemiş eski iadeler de kapanır. Negatif sonuç defterin tutarsız olduğunu gösterir.
    /// </summary>
    public static decimal ReturnDeduction(decimal billed, decimal target) => billed - target;

    /// <summary>İade iptalinde deftere geri eklenecek miktar: hedefin eksiği; sıfırın altına inmez, iptal edilen iadenin miktarını aşmaz.</summary>
    public static decimal ReturnRestore(decimal billed, decimal target, decimal cancelled) => Math.Clamp(target - billed, 0m, cancelled);

    /// <summary>Kaynak sipariş kalemi bağlı kalemlerin miktarı, sipariş kalemi başına toplanmış.</summary>
    public static Dictionary<Guid, decimal> SumBySource(IEnumerable<InvoiceLine> lines) =>
        lines.Where(l => l.SourceOrderLineId is not null)
            .GroupBy(l => l.SourceOrderLineId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
}

/// <summary>
/// Sipariş kalemi faturalama defteri (dilim 5): taslakta rezerve edilen ya da kesilmiş miktarı sipariş kalemi başına tutar. Yazımlar çağıranın
/// işleminde (kayıt boru hattının işlemi) yapılır; satır sürüm belirteci eşzamanlı rezervde ikincisini reddeder. Yalnız satış faturası bağlanır.
/// </summary>
internal sealed class OrderBillingLedger(IModuleData data)
{
    /// <summary>Kalem başına faturalanan miktar (defterde satırı olmayan kalem yoktur = 0).</summary>
    public async Task<Dictionary<Guid, decimal>> BilledAsync(Guid orderId, CancellationToken cancellationToken) =>
        await data.Set<OrderLineBilling>().AsNoTracking().Where(b => b.OrderId == orderId)
            .ToDictionaryAsync(b => b.OrderLineId, b => b.BilledQuantity, cancellationToken);

    /// <summary>Sipariş başka şirkette (bakiyesi olan satırla) faturalanmış mı?</summary>
    public Task<bool> BilledInOtherCompanyAsync(Guid orderId, Guid companyId, CancellationToken cancellationToken) =>
        data.Set<OrderLineBilling>().AsNoTracking().AnyAsync(b => b.OrderId == orderId && b.CompanyId != companyId && b.BilledQuantity > 0m, cancellationToken);

    /// <summary>
    /// Miktarları rezerve eder. Hata varsa (başka şirkette faturalanmış, kalan aşımı) hiçbir şey yazılmaz ve hata listesi döner.
    /// <paramref name="effective"/> sipariş kaleminin etkin miktarıdır.
    /// </summary>
    public async Task<List<RecordFieldError>> ReserveAsync(
        Guid companyId, Guid orderId, IReadOnlyDictionary<Guid, decimal> quantities, IReadOnlyDictionary<Guid, decimal> effective, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        if (quantities.Count == 0)
        {
            return errors;
        }

        if (await BilledInOtherCompanyAsync(orderId, companyId, cancellationToken))
        {
            errors.Add(new RecordFieldError("companyId", AccountingMessages.OrderBilling.OtherCompany));
            return errors;
        }

        List<Guid> ids = [.. quantities.Keys];
        Dictionary<Guid, OrderLineBilling> rows = await data.Set<OrderLineBilling>().Where(b => ids.Contains(b.OrderLineId))
            .ToDictionaryAsync(b => b.OrderLineId, cancellationToken);
        foreach ((Guid lineId, decimal quantity) in quantities)
        {
            decimal billed = rows.TryGetValue(lineId, out OrderLineBilling? existing) ? existing.BilledQuantity : 0m;
            decimal limit = effective.GetValueOrDefault(lineId);
            if (!BillingMath.Fits(limit, billed, quantity))
            {
                errors.Add(new RecordFieldError("lines", AccountingMessages.OrderBilling.QuantityExceeds(BillingMath.Remaining(limit, billed))));
            }
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        foreach ((Guid lineId, decimal quantity) in quantities)
        {
            if (rows.TryGetValue(lineId, out OrderLineBilling? row))
            {
                row.BilledQuantity += quantity;
                row.CompanyId = companyId;
                row.Version++;
                row.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                data.Set<OrderLineBilling>().Add(new OrderLineBilling { CompanyId = companyId, OrderId = orderId, OrderLineId = lineId, BilledQuantity = quantity });
            }
        }

        return errors;
    }

    /// <summary>
    /// Miktarları serbest bırakır (taslak silme, kesilmiş fatura iptali). Defter faturadan küçükse veri tutarsızdır: sessizce kırpılmaz,
    /// işlem geri alınır.
    /// </summary>
    public async Task ReleaseAsync(IReadOnlyDictionary<Guid, decimal> quantities, CancellationToken cancellationToken)
    {
        if (quantities.Count == 0)
        {
            return;
        }

        List<Guid> ids = [.. quantities.Keys];
        Dictionary<Guid, OrderLineBilling> rows = await data.Set<OrderLineBilling>().Where(b => ids.Contains(b.OrderLineId))
            .ToDictionaryAsync(b => b.OrderLineId, cancellationToken);
        foreach ((Guid lineId, decimal quantity) in quantities)
        {
            if (!rows.TryGetValue(lineId, out OrderLineBilling? row) || row.BilledQuantity < quantity)
            {
                throw new RecordValidationException([new RecordFieldError("lines", AccountingMessages.OrderBilling.LedgerMismatch)]);
            }

            row.BilledQuantity -= quantity;
            row.Version++;
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Taslak kalem değişimi: azalan miktar serbest bırakılır, artan miktar rezerve edilir (kalan aşımı hata). Etkin miktarlar yalnızca artış
    /// varsa <paramref name="loadEffective"/> ile alınır (azaltmak sipariş tutarlarını görme izni istemez).
    /// </summary>
    public async Task<List<RecordFieldError>> AdjustAsync(
        Guid companyId, Guid orderId, IReadOnlyDictionary<Guid, decimal> before, IReadOnlyDictionary<Guid, decimal> after,
        Func<CancellationToken, Task<(IReadOnlyDictionary<Guid, decimal>? Effective, RecordError? Error)>> loadEffective, CancellationToken cancellationToken)
    {
        Dictionary<Guid, decimal> deltas = BillingMath.Deltas(before, after);
        Dictionary<Guid, decimal> increases = deltas.Where(d => d.Value > 0m).ToDictionary(d => d.Key, d => d.Value);
        List<RecordFieldError> errors = [];
        if (increases.Count > 0)
        {
            (IReadOnlyDictionary<Guid, decimal>? effective, RecordError? error) = await loadEffective(cancellationToken);
            if (effective is null)
            {
                errors.Add(error is null
                    ? new RecordFieldError("lines", AccountingMessages.OrderBilling.OrdersUnavailable)
                    : new RecordFieldError("lines", error.Message) { MessageKey = error.MessageKey, MessageArgs = error.MessageArgs });
                return errors;
            }

            errors = await ReserveAsync(companyId, orderId, increases, effective, cancellationToken);
            if (errors.Count > 0)
            {
                return errors;
            }
        }

        await ReleaseAsync(deltas.Where(d => d.Value < 0m).ToDictionary(d => d.Key, d => -d.Value), cancellationToken);
        return errors;
    }
}
