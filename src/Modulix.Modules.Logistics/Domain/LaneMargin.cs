using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Domain;

/// <summary>Marj hesabının girdisi olan tarife değeri (entity'den bağımsız; entity sonradan buna eşlenir).</summary>
public readonly record struct RateValue(Guid Id, DateOnly ValidFrom, DateOnly? ValidTo, decimal Amount, string Currency, string Unit, bool IsActive);

/// <summary>Tarife seçimi ve geçerlilik aralığı kuralları (saf; veritabanı gerektirmez).</summary>
public static class LaneRateResolver
{
    /// <summary>
    /// <paramref name="day"/> gününde geçerli etkin tarife; yoksa null. Aralık kapalıdır (ValidFrom ve ValidTo dahil), ValidTo boşsa süresizdir.
    /// Etkin tarifelerin çakışmaması beklenir; yine de birden çok çıkarsa sessiz belirsizlik olmasın diye en yeni ValidFrom'lu seçilir.
    /// </summary>
    public static RateValue? Current(IEnumerable<RateValue> rates, DateOnly day)
    {
        RateValue? best = null;
        foreach (RateValue rate in rates)
        {
            if (!rate.IsActive || rate.ValidFrom > day || (rate.ValidTo is DateOnly to && to < day))
            {
                continue;
            }

            if (best is null || rate.ValidFrom > best.Value.ValidFrom)
            {
                best = rate;
            }
        }

        return best;
    }

    /// <summary>İki kapalı tarih aralığı kesişiyor mu? Boş bitiş süresiz demektir (ardışık günler kesişmez).</summary>
    public static bool Overlaps(DateOnly aFrom, DateOnly? aTo, DateOnly bFrom, DateOnly? bTo)
    {
        bool aStartsBeforeBEnds = bTo is null || aFrom <= bTo.Value;
        bool bStartsBeforeAEnds = aTo is null || bFrom <= aTo.Value;
        return aStartsBeforeBEnds && bStartsBeforeAEnds;
    }
}

/// <summary>Satış ve maliyet tarifesinden marj hesabı (decimal; iki ondalığa AwayFromZero yuvarlama).</summary>
public static class LaneMargin
{
    /// <summary>
    /// Marj = satış - maliyet; yüzde = marj / satış * 100. Hesaplanamazsa neden döner; öncelik sırası:
    /// satış yok, maliyet yok, para birimi farklı, birim farklı.
    /// </summary>
    public static (decimal? Margin, decimal? MarginPercent, string? Reason) Compute(RateValue? sale, RateValue? cost)
    {
        if (sale is null)
        {
            return (null, null, LaneMarginReasons.NoSale);
        }

        if (cost is null)
        {
            return (null, null, LaneMarginReasons.NoCost);
        }

        if (!string.Equals(sale.Value.Currency, cost.Value.Currency, StringComparison.Ordinal))
        {
            return (null, null, LaneMarginReasons.CurrencyMismatch);
        }

        if (!string.Equals(sale.Value.Unit, cost.Value.Unit, StringComparison.Ordinal))
        {
            return (null, null, LaneMarginReasons.UnitMismatch);
        }

        decimal margin = sale.Value.Amount - cost.Value.Amount;
        decimal percent = margin / sale.Value.Amount * 100m;
        return (Math.Round(margin, 2, MidpointRounding.AwayFromZero), Math.Round(percent, 2, MidpointRounding.AwayFromZero), null);
    }

    /// <summary>Satırları marja göre azalan sıralar; marjı hesaplanamayanlar sonda kalır. Sıra kararlıdır (eşitlerde giriş sırası korunur).</summary>
    public static List<T> Order<T>(IEnumerable<T> rows, Func<T, decimal?> margin) =>
        [.. rows.OrderBy(r => margin(r) is null ? 1 : 0).ThenByDescending(r => margin(r) ?? 0m)];
}

/// <summary>Tarife tutarı doğrulama kuralı.</summary>
public static class LaneRateRules
{
    public const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>Tutar sıfırdan büyük, en çok 2 ondalıklı ve üst sınırı aşmayan değer olmalı.</summary>
    public static bool IsValidAmount(decimal amount) =>
        amount > 0m && amount <= MaxAmount && decimal.Round(amount, 2) == amount;
}
