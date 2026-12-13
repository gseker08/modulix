using Modulix.Core.Contracts.Pricing;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Hacim indirimi aralık doğrulaması, seçimi ve uygulaması (veritabanı gerektirmez).</summary>
public class VolumeDiscountTests
{
    private static readonly VolumeDiscountRange[] Ranges =
    [
        new(5m, 9m, 10m),
        new(10m, 24m, 15m),
        new(50m, null, 25m),
    ];

    [Fact]
    public void Gecerli_araliklar_bosluklu_olsa_da_kabul_edilir()
    {
        VolumeRangeRules.Validate(PricingRules.DiscountKindPercent, Ranges);
        VolumeRangeRules.Validate(PricingRules.DiscountKindAmount, []);
    }

    [Fact]
    public void Pick_uclari_dahil_secer_boslukta_bos_doner()
    {
        Assert.Equal(10m, VolumeDiscount.Pick(Ranges, 5m)?.Value);
        Assert.Equal(10m, VolumeDiscount.Pick(Ranges, 9m)?.Value);
        Assert.Equal(15m, VolumeDiscount.Pick(Ranges, 10m)?.Value);
        Assert.Null(VolumeDiscount.Pick(Ranges, 4m));
        Assert.Null(VolumeDiscount.Pick(Ranges, 30m));
        Assert.Equal(25m, VolumeDiscount.Pick(Ranges, 1000m)?.Value);
    }

    [Theory]
    [InlineData(5, 10, 10, 20)]
    [InlineData(5, 10, 8, 12)]
    [InlineData(1, 5, 5, 6)]
    public void Ortusme_reddedilir(int b1, int e1, int b2, int e2)
    {
        PricingException ex = Assert.Throws<PricingException>(() => VolumeRangeRules.Validate(PricingRules.DiscountKindPercent,
            [new(b1, e1, 10m), new(b2, e2, 10m)]));
        Assert.Equal(PricingErrors.TierOverlap, ex.Code);
    }

    [Fact]
    public void Ikinci_acik_uc_ve_ortada_acik_uc_reddedilir()
    {
        Assert.Throws<PricingException>(() => VolumeRangeRules.Validate(PricingRules.DiscountKindPercent,
            [new(1m, null, 10m), new(5m, null, 20m)]));
        Assert.Throws<PricingException>(() => VolumeRangeRules.Validate(PricingRules.DiscountKindPercent,
            [new(1m, null, 10m), new(5m, 9m, 20m)]));
    }

    [Theory]
    [InlineData(PricingRules.DiscountKindPercent, 0, 1, 5, PricingErrors.InvalidRate)]
    [InlineData(PricingRules.DiscountKindPercent, 101, 1, 5, PricingErrors.InvalidRate)]
    [InlineData(PricingRules.DiscountKindAmount, 0, 1, 5, PricingErrors.InvalidRate)]
    [InlineData(PricingRules.DiscountKindAmount, 5, 0, 5, PricingErrors.InvalidQuantity)]
    [InlineData(PricingRules.DiscountKindAmount, 5, 6, 5, PricingErrors.InvalidQuantity)]
    public void Gecersiz_deger_ve_aralik_reddedilir(string kind, int value, int begin, int end, string code)
    {
        PricingException ex = Assert.Throws<PricingException>(() => VolumeRangeRules.Validate(kind, [new(begin, end, value)]));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Gecersiz_tur_reddedilir()
    {
        Assert.Throws<PricingException>(() => VolumeRangeRules.Validate("Foo", Ranges));
        Assert.Throws<PricingException>(() => VolumeDiscount.Apply("Foo", 1m, 10m, 1m));
    }

    [Fact]
    public void Yuzde_indirimi_toplama_uygulanir()
    {
        Assert.Equal(900m, VolumeDiscount.Apply(PricingRules.DiscountKindPercent, 10m, 1000m, 10m));
        Assert.Equal(33.33m, VolumeDiscount.Apply(PricingRules.DiscountKindPercent, 0.01m, 33.3333m, 1m));
    }

    [Fact]
    public void Tutar_indirimi_birim_basinadir_ve_sifira_kistirilir()
    {
        Assert.Equal(950m, VolumeDiscount.Apply(PricingRules.DiscountKindAmount, 5m, 1000m, 10m));
        Assert.Equal(0m, VolumeDiscount.Apply(PricingRules.DiscountKindAmount, 500m, 1000m, 10m));
    }
}
