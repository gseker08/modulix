using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Pricing;

/// <summary>
/// Fiyat kalemi yöntem formülleri, yuvarlama ve satılabilir miktar denetimi (saf; veritabanı gerektirmez).
/// Formül: liste yüzdesi = liste fiyatı × %/100; markup = maliyet × (1 + %/100); marj = maliyet / (1 − %/100).
/// Kural ihlali <see cref="PricingException"/> ile bildirilir.
/// </summary>
public static class PriceItemFormula
{
    /// <summary>Miktarda izin verilen en çok ondalık hane (WholeAndFractional).</summary>
    public const int MaxFractionDigits = 4;

    /// <summary>Yönteme göre kalem birimi fiyatı (yuvarlamasız). Amount için hesap yoktur; fiyat elle girilir.</summary>
    public static decimal Compute(string method, decimal? percent, decimal? listPrice, decimal? currentCost, decimal? standardCost)
    {
        if (!PricingRules.PricingMethods.Contains(method) || method == PricingRules.PricingAmount)
        {
            throw new PricingException(PricingErrors.InvalidRule, "Fiyat yöntemi hesaplanabilir bir yöntem değil.");
        }

        if (percent is not { } pct)
        {
            throw new PricingException(PricingErrors.InvalidRate, "Bu yöntem için yüzde zorunludur.");
        }

        decimal price;
        if (method == PricingRules.PricingPercentOfList)
        {
            if (pct <= 0m)
            {
                throw new PricingException(PricingErrors.InvalidRate, "Liste yüzdesi sıfırdan büyük olmalıdır.");
            }

            price = Base(listPrice) * pct / 100m;
        }
        else
        {
            bool margin = method is PricingRules.PricingMarginCurrentCost or PricingRules.PricingMarginStandardCost;
            bool current = method is PricingRules.PricingMarkupCurrentCost or PricingRules.PricingMarginCurrentCost;
            if (pct < 0m || (margin && pct >= 100m))
            {
                throw new PricingException(PricingErrors.InvalidRate,
                    margin ? "Marj yüzdesi 0 ile 100 arasında (100 hariç) olmalıdır." : "Markup yüzdesi negatif olamaz.");
            }

            decimal cost = Base(current ? currentCost : standardCost);
            price = margin ? cost / (1m - pct / 100m) : cost * (1m + pct / 100m);
        }

        return EnsurePositive(price);
    }

    /// <summary>Hesaplanan fiyatı yuvarlar. Politika None ise seçenek ve tutar boş olmalıdır; değilse ikisi zorunludur.</summary>
    public static decimal Round(decimal price, string policy, string? option, decimal? amount)
    {
        if (!PricingRules.RoundingPolicies.Contains(policy))
        {
            throw new PricingException(PricingErrors.InvalidRule, "Yuvarlama politikası geçersiz.");
        }

        if (policy == PricingRules.RoundingNone)
        {
            if (option is not null || amount is not null)
            {
                throw new PricingException(PricingErrors.InvalidRule, "Yuvarlama yokken seçenek ve tutar girilemez.");
            }

            return price;
        }

        if (option is null || !PricingRules.RoundingOptions.Contains(option) || amount is not { } a)
        {
            throw new PricingException(PricingErrors.InvalidRule, "Yuvarlama için seçenek ve tutar zorunludur.");
        }

        if (a < 0m || Math.Round(a, 2) != a)
        {
            throw new PricingException(PricingErrors.InvalidRule, "Yuvarlama tutarı en çok 2 ondalıklı ve negatif olmayan bir sayı olmalıdır.");
        }

        // Adaylar: k × adım + kayma. MultipleOf: adım a, kayma 0. EndsIn: a < 1 ise adım 1, değilse 10^(tam kısım hane sayısı).
        decimal step;
        decimal offset;
        if (option == PricingRules.RoundingMultipleOf)
        {
            if (a <= 0m)
            {
                throw new PricingException(PricingErrors.InvalidRule, "Katı olacak tutar sıfırdan büyük olmalıdır.");
            }

            step = a;
            offset = 0m;
        }
        else
        {
            step = 1m;
            for (decimal whole = Math.Floor(a); whole >= 1m; whole = Math.Floor(whole / 10m))
            {
                step *= 10m;
            }

            if (a < 1m)
            {
                step = 1m;
            }

            offset = a;
        }

        decimal up = Math.Ceiling((price - offset) / step) * step + offset;
        decimal down = Math.Floor((price - offset) / step) * step + offset;
        decimal result = policy switch
        {
            PricingRules.RoundingUp => up,
            PricingRules.RoundingDown => down,
            _ => price - down < up - price ? down : up,
        };
        return EnsurePositive(result);
    }

    /// <summary>Kalem birimine çevrilmiş miktarın satılabilirliği. Whole: tam sayı; NoControl: ürün hassasiyeti; WholeAndFractional: en çok 4 hane, ürün hassasiyetini gevşetmez.</summary>
    public static void ValidateQuantity(string selling, decimal quantityInItemUnit, int productPrecision)
    {
        if (quantityInItemUnit <= 0m)
        {
            throw new PricingException(PricingErrors.InvalidQuantity, "Miktar sıfırdan büyük olmalıdır.");
        }

        if (!PricingRules.QuantitySellingOptions.Contains(selling))
        {
            throw new PricingException(PricingErrors.InvalidRule, "Satılabilir miktar seçeneği geçersiz.");
        }

        int allowed = selling switch
        {
            PricingRules.QuantityWhole => 0,
            PricingRules.QuantityWholeAndFractional => Math.Min(MaxFractionDigits, Math.Max(0, productPrecision)),
            _ => Math.Max(0, productPrecision),
        };
        if (Math.Round(quantityInItemUnit, allowed) != quantityInItemUnit)
        {
            throw new PricingException(PricingErrors.InvalidQuantity,
                allowed == 0 ? "Miktar tam sayı olmalıdır." : $"Miktar en çok {allowed} ondalık hane içerebilir.");
        }
    }

    private static decimal Base(decimal? value)
    {
        if (value is not { } v || v <= 0m)
        {
            throw new PricingException(PricingErrors.InvalidRule, "Hesap için gereken liste fiyatı ya da maliyet tanımlı değil.");
        }

        return v;
    }

    private static decimal EnsurePositive(decimal price)
    {
        if (price <= 0m)
        {
            throw new PricingException(PricingErrors.NegativePrice, "Hesaplanan fiyat sıfırdan büyük olmalıdır.");
        }

        return price;
    }
}
