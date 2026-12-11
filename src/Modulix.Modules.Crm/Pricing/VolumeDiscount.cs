using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Pricing;

/// <summary>Hacim indirimi aralığı: [Begin, End] iki ucu dahil, kalem biriminde miktar; End boşsa "ve üzeri".</summary>
public sealed record VolumeDiscountRange(decimal Begin, decimal? End, decimal Value);

/// <summary>Hacim indirimi aralık kuralları (saf; veritabanı gerektirmez). İhlal <see cref="PricingException"/> ile bildirilir.</summary>
public static class VolumeRangeRules
{
    /// <summary>Aralıkları doğrular: tür, değer sınırı, End >= Begin, örtüşme yok, yalnız bir açık uç ve o en sonda. Boşluk serbesttir.</summary>
    public static void Validate(string kind, IReadOnlyList<VolumeDiscountRange> ranges)
    {
        if (!PricingRules.DiscountKinds.Contains(kind))
        {
            throw new PricingException(PricingErrors.InvalidRule, "İndirim türü geçersiz.");
        }

        foreach (VolumeDiscountRange range in ranges)
        {
            if (range.Begin <= 0m)
            {
                throw new PricingException(PricingErrors.InvalidQuantity, "Aralık başlangıcı sıfırdan büyük olmalıdır.");
            }

            if (range.End is { } end && end < range.Begin)
            {
                throw new PricingException(PricingErrors.InvalidQuantity, "Aralık sonu başlangıçtan küçük olamaz.");
            }

            if (kind == PricingRules.DiscountKindPercent && (range.Value <= 0m || range.Value > 100m))
            {
                throw new PricingException(PricingErrors.InvalidRate, "İndirim yüzdesi 0'dan büyük, en çok 100 olmalıdır.");
            }

            if (kind == PricingRules.DiscountKindAmount && range.Value <= 0m)
            {
                throw new PricingException(PricingErrors.InvalidRate, "İndirim tutarı sıfırdan büyük olmalıdır.");
            }
        }

        List<VolumeDiscountRange> sorted = ranges.OrderBy(r => r.Begin).ToList();
        for (int i = 0; i < sorted.Count - 1; i++)
        {
            VolumeDiscountRange current = sorted[i];
            if (current.End is not { } end)
            {
                throw new PricingException(PricingErrors.TierOverlap, "Açık uçlu (ve üzeri) aralık en sonda olmalı ve tek olmalıdır.");
            }

            if (end >= sorted[i + 1].Begin)
            {
                throw new PricingException(PricingErrors.TierOverlap, "İndirim aralıkları örtüşemez.");
            }
        }
    }
}

/// <summary>Hacim indirimi seçimi ve uygulaması (saf).</summary>
public static class VolumeDiscount
{
    /// <summary>Miktarın düştüğü aralığı döndürür (uçlar dahil); boşlukta null.</summary>
    public static VolumeDiscountRange? Pick(IReadOnlyList<VolumeDiscountRange> ranges, decimal quantity)
    {
        return ranges
            .Where(r => quantity >= r.Begin && (r.End is not { } end || quantity <= end))
            .OrderBy(r => r.Begin)
            .FirstOrDefault();
    }

    /// <summary>
    /// İndirimli toplam. Percent: toplam × (1 − v/100). Amount: toplam − v × miktar (kalem birimi başına), 0'a kıstırılır.
    /// Sonuç <see cref="MoneyRounding"/> ile yuvarlanır.
    /// </summary>
    public static decimal Apply(string kind, decimal value, decimal total, decimal quantity)
    {
        decimal result = kind switch
        {
            PricingRules.DiscountKindPercent => total * (1m - value / 100m),
            PricingRules.DiscountKindAmount => total - value * quantity,
            _ => throw new PricingException(PricingErrors.InvalidRule, "İndirim türü geçersiz."),
        };

        return MoneyRounding.Round(Math.Max(0m, result));
    }
}
