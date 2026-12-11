using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Fiyat kalemi formülleri, yuvarlama ve satılabilir miktar kuralları (veritabanı gerektirmez).</summary>
public class PriceItemFormulaTests
{
    [Fact]
    public void Liste_yuzdesi_liste_fiyatindan_hesaplanir()
    {
        Assert.Equal(80m, PriceItemFormula.Compute(PricingRules.PricingPercentOfList, 80m, 100m, null, null));
        Assert.Equal(150m, PriceItemFormula.Compute(PricingRules.PricingPercentOfList, 150m, 100m, null, null));
    }

    [Fact]
    public void Markup_ve_marj_maliyetten_hesaplanir()
    {
        Assert.Equal(120m, PriceItemFormula.Compute(PricingRules.PricingMarkupCurrentCost, 20m, null, 100m, null));
        Assert.Equal(125m, PriceItemFormula.Compute(PricingRules.PricingMarginStandardCost, 20m, null, null, 100m));
        Assert.Equal(150m, PriceItemFormula.Compute(PricingRules.PricingMarkupStandardCost, 50m, null, 999m, 100m));
        Assert.Equal(200m, PriceItemFormula.Compute(PricingRules.PricingMarginCurrentCost, 50m, null, 100m, 999m));
        Assert.Equal(100m, PriceItemFormula.Compute(PricingRules.PricingMarkupCurrentCost, 0m, null, 100m, null));
    }

    [Theory]
    [InlineData(PricingRules.PricingMarginCurrentCost, 100)]
    [InlineData(PricingRules.PricingMarginStandardCost, 120)]
    [InlineData(PricingRules.PricingMarginCurrentCost, -1)]
    [InlineData(PricingRules.PricingMarkupCurrentCost, -5)]
    [InlineData(PricingRules.PricingPercentOfList, 0)]
    [InlineData(PricingRules.PricingPercentOfList, -10)]
    public void Yuzde_araligi_disi_reddedilir(string method, int percent)
    {
        PricingException ex = Assert.Throws<PricingException>(() => PriceItemFormula.Compute(method, percent, 100m, 100m, 100m));
        Assert.Equal(PricingErrors.InvalidRate, ex.Code);
    }

    [Fact]
    public void Yuzde_eksikse_taban_eksikse_ya_da_amount_ise_hata()
    {
        Assert.Throws<PricingException>(() => PriceItemFormula.Compute(PricingRules.PricingPercentOfList, null, 100m, null, null));
        Assert.Throws<PricingException>(() => PriceItemFormula.Compute(PricingRules.PricingPercentOfList, 50m, null, null, null));
        Assert.Throws<PricingException>(() => PriceItemFormula.Compute(PricingRules.PricingMarkupCurrentCost, 10m, 100m, null, 100m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Compute(PricingRules.PricingAmount, 10m, 100m, 100m, 100m));
    }

    [Theory]
    [InlineData("Up", "MultipleOf", 5, 12.01, 15)]
    [InlineData("Down", "MultipleOf", 5, 14.99, 10)]
    [InlineData("Nearest", "MultipleOf", 5, 12.4, 10)]
    [InlineData("Nearest", "MultipleOf", 5, 12.6, 15)]
    [InlineData("Nearest", "MultipleOf", 5, 12.5, 15)]
    [InlineData("Up", "MultipleOf", 5, 15, 15)]
    [InlineData("Up", "EndsIn", 0.99, 12.01, 12.99)]
    [InlineData("Down", "EndsIn", 0.99, 12.01, 11.99)]
    [InlineData("Down", "EndsIn", 0.99, 12.99, 12.99)]
    [InlineData("Nearest", "EndsIn", 0.99, 12.4, 11.99)]
    [InlineData("Nearest", "EndsIn", 0.99, 12.5, 12.99)]
    [InlineData("Up", "EndsIn", 9, 12, 19)]
    [InlineData("Up", "EndsIn", 9, 5, 9)]
    [InlineData("Down", "EndsIn", 9, 28, 19)]
    [InlineData("Down", "EndsIn", 9, 29, 29)]
    [InlineData("Nearest", "EndsIn", 9, 13.99, 9)]
    [InlineData("Nearest", "EndsIn", 9, 14, 19)]
    [InlineData("Nearest", "EndsIn", 9, 14.01, 19)]
    [InlineData("Nearest", "EndsIn", 9, 24, 29)]
    public void Yuvarlama_politika_ve_secenek(string policy, string option, double amount, double price, double expected)
    {
        Assert.Equal((decimal)expected, PriceItemFormula.Round((decimal)price, policy, option, (decimal)amount));
    }

    [Fact]
    public void Yuvarlama_none_fiyati_degistirmez_ve_tutari_reddeder()
    {
        Assert.Equal(12.345m, PriceItemFormula.Round(12.345m, PricingRules.RoundingNone, null, null));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingNone, null, 5m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingNone, PricingRules.RoundingEndsIn, null));
    }

    [Fact]
    public void Yuvarlama_eksik_secenek_gecersiz_tutar_ve_sifir_sonuc_reddedilir()
    {
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingUp, null, 5m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingUp, PricingRules.RoundingMultipleOf, null));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingUp, PricingRules.RoundingMultipleOf, 0m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(12m, PricingRules.RoundingUp, PricingRules.RoundingMultipleOf, 0.005m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(3m, PricingRules.RoundingDown, PricingRules.RoundingMultipleOf, 5m));
        Assert.Throws<PricingException>(() => PriceItemFormula.Round(5m, PricingRules.RoundingDown, PricingRules.RoundingEndsIn, 9m));
    }

    [Fact]
    public void Miktar_whole_tam_sayi_ister()
    {
        PriceItemFormula.ValidateQuantity(PricingRules.QuantityWhole, 3m, 2);
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityWhole, 1.5m, 2));
    }

    [Fact]
    public void Miktar_nocontrol_urun_hassasiyetine_bakar()
    {
        PriceItemFormula.ValidateQuantity(PricingRules.QuantityNoControl, 1.25m, 2);
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityNoControl, 1.255m, 2));
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityNoControl, 1.5m, 0));
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityNoControl, 0m, 0));
    }

    [Fact]
    public void Miktar_wholeandfractional_dort_haneyi_asmaz_ve_urunu_gevsetmez()
    {
        PriceItemFormula.ValidateQuantity(PricingRules.QuantityWholeAndFractional, 1.5m, 4);
        PriceItemFormula.ValidateQuantity(PricingRules.QuantityWholeAndFractional, 1.2345m, 6);
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityWholeAndFractional, 1.23456m, 6));
        Assert.Throws<PricingException>(() => PriceItemFormula.ValidateQuantity(PricingRules.QuantityWholeAndFractional, 1.5m, 0));
    }
}
