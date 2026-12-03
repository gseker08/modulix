using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Tests;

/// <summary>ADR-0061 dilim 2: kalıcı indirim yüzdesinin bellekteki hesabı (veritabanı sütunu aynı formül; uçlar sıkıştırılır).</summary>
public class QuoteDiscountTests
{
    [Theory]
    [InlineData(1000, 200, 20)]
    [InlineData(3, 1, 33.33)]
    [InlineData(3, 2, 66.67)]
    [InlineData(800, 0.04, 0.01)] // 0.005 yarımı sıfırdan uzağa yuvarlanır (SQL ROUND ile aynı)
    [InlineData(0, 0, 0)]
    [InlineData(0, 50, 0)]
    [InlineData(100, -5, 0)]
    [InlineData(100, 100, 100)]
    [InlineData(100, 150, 100)]
    public void Percent_is_rounded_to_two_digits_and_clamped(decimal listTotal, decimal discountTotal, decimal expected) =>
        Assert.Equal(expected, QuoteDiscount.Percent(listTotal, discountTotal));

    [Fact]
    public void The_database_expression_uses_the_same_columns_and_bounds()
    {
        Assert.Contains("[DiscountTotal] * 100 / [ListTotal]", QuoteDiscount.PercentSql, StringComparison.Ordinal);
        Assert.Contains("THEN 100", QuoteDiscount.PercentSql, StringComparison.Ordinal);
        Assert.Contains("ROUND(", QuoteDiscount.PercentSql, StringComparison.Ordinal);
    }
}
