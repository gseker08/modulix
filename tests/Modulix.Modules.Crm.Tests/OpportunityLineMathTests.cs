using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Fırsat ürün satırı matematiği: miktar × birim fiyat − indirim; yuvarlama teklif hesabıyla aynıdır.</summary>
public class OpportunityLineMathTests
{
    [Theory]
    [InlineData(2, 100, "None", 0, 200)]
    [InlineData(3, 33.33, "None", 0, 99.99)]
    [InlineData(2, 100, "Percent", 10, 180)]
    [InlineData(1, 99.99, "Percent", 15, 84.99)] // 14.9985 -> 15.00 (sıfırdan uzağa), 99.99 - 15.00
    [InlineData(2, 100, "Amount", 50, 150)]
    [InlineData(1.5, 10, "Amount", 15, 0)]
    [InlineData(0.333, 10, "None", 0, 3.33)]
    [InlineData(1, 0, "None", 0, 0)]
    public void Calculate_applies_discount_and_rounds_money(double quantity, double price, string kind, double value, double expected)
    {
        var result = OpportunityLineMath.Calculate((decimal)quantity, (decimal)price, kind, (decimal)value);

        Assert.Null(result.ErrorField);
        Assert.Equal((decimal)expected, result.Total);
    }

    [Theory]
    [InlineData(0, 10, "None", 0, "quantity")]
    [InlineData(-1, 10, "None", 0, "quantity")]
    [InlineData(1, -0.01, "None", 0, "unitPrice")]
    [InlineData(1, 10, "Percent", 101, "discountValue")]
    [InlineData(1, 10, "Percent", -1, "discountValue")]
    [InlineData(1, 10, "Amount", 10.01, "discountValue")]
    [InlineData(1, 10, "Amount", -1, "discountValue")]
    [InlineData(1, 10, "Bilinmeyen", 0, "discountKind")]
    public void Calculate_rejects_invalid_input(double quantity, double price, string kind, double value, string field)
    {
        var result = OpportunityLineMath.Calculate((decimal)quantity, (decimal)price, kind, (decimal)value);

        Assert.Equal(field, result.ErrorField);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData(12, 10, "None", 0, 6, 114)]
    [InlineData(12, 10, "Percent", 10, 6, 102.6)] // elle yüzde hacim sonrası tutara
    [InlineData(12, 10, "Amount", 114, 6, 0)]
    [InlineData(1, 10, "None", 0, 25, 0)] // hacim indirimi satırı eksiye düşürmez
    public void Calculate_applies_the_volume_discount_before_the_manual_discount(
        double quantity, double price, string kind, double value, double volume, double expected)
    {
        var result = OpportunityLineMath.Calculate((decimal)quantity, (decimal)price, kind, (decimal)value, (decimal)volume);

        Assert.Null(result.ErrorField);
        Assert.Equal((decimal)expected, result.Total);
    }

    [Fact]
    public void Calculate_rejects_a_fixed_discount_above_the_volume_discounted_amount()
    {
        var result = OpportunityLineMath.Calculate(12m, 10m, "Amount", 115m, 6m);

        Assert.Equal("discountValue", result.ErrorField);
    }
}
