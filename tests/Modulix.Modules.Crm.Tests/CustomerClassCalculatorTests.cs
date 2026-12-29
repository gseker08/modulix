using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Segmentation;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Otomatik müşteri sınıfı hesabı: ciro payı, sabit tutar ve satışı olmayan firma.</summary>
public class CustomerClassCalculatorTests
{
    private static readonly CustomerClassDefinition[] Classes =
    [
        new("a", "A", true, SharePercent: 80, MinAmount: 1000),
        new("eski", "Eski", false, SharePercent: 1, MinAmount: 1),
        new("b", "B", true, SharePercent: 95, MinAmount: 100),
        new("c", "C", true, SharePercent: 100, MinAmount: 0),
    ];

    [Fact]
    public void Share_uses_the_cumulative_share_of_the_companies_before() =>
        Assert.Equal<IEnumerable<string?>>(["a", "b", "c"], Share(80, 15, 5));

    [Fact]
    public void Largest_company_is_always_in_the_first_class() => Assert.Equal<IEnumerable<string?>>(["a", "c"], Share(99, 1));

    [Fact]
    public void Equal_revenue_shares_the_class()
    {
        // 50 + 50: ikincinin öncesindeki pay %50'dir, ama eşit cirolular birlikte değerlendirilir.
        Assert.Equal<IEnumerable<string?>>(["a", "a"], Share(50, 50));
        Assert.Equal<IEnumerable<string?>>(["a", "a", "a"], Share(40, 40, 40));
    }

    [Fact]
    public void Revenue_equal_to_the_threshold_enters_the_class() =>
        Assert.Equal<IEnumerable<string?>>(["a", "b", "b", "c"], Run(SegmentationRules.MethodFixedAmount, SegmentationRules.UnclassifiedNone, 1000, 999.99m, 100, 99.99m));

    [Theory]
    [InlineData(SegmentationRules.UnclassifiedNone, null)]
    [InlineData(SegmentationRules.UnclassifiedLowest, "c")]
    public void Companies_without_sales_follow_the_setting(string mode, string? expected)
    {
        Assert.Equal<IEnumerable<string?>>(["a", expected], Run(SegmentationRules.MethodTurnoverShare, mode, 10, 0));
        // Toplam ciro sıfırsa herkes satışı olmayandır (sabit tutarda 0 eşiğine de girmez).
        Assert.Equal<IEnumerable<string?>>([expected, expected], Run(SegmentationRules.MethodTurnoverShare, mode, 0, 0));
        Assert.Equal<IEnumerable<string?>>([expected], Run(SegmentationRules.MethodFixedAmount, mode, 0));
    }

    private static string?[] Share(params decimal[] amounts) =>
        Run(SegmentationRules.MethodTurnoverShare, SegmentationRules.UnclassifiedNone, amounts);

    private static string?[] Run(string method, string mode, params decimal[] amounts)
    {
        Guid[] companies = [.. amounts.Select(_ => Guid.NewGuid())];
        var turnover = companies.Zip(amounts).ToDictionary(p => p.First, p => p.Second);
        var result = CustomerClassCalculator.Calculate(companies, turnover, Classes, method, mode);
        return [.. companies.Select(id => result[id])];
    }
}
