using Modulix.Core.Contracts.Pricing;

namespace Modulix.Core.Tests.Pricing;

/// <summary>Teklif hesaplama motoru: indirim sırası, genel indirim dağıtımı, vergi grupları, opsiyonel/paket/tekrarlayan kalemler.</summary>
public class QuoteCalculatorTests
{
    private static readonly QuotePolicy Exclusive = new(false);

    private static QuoteLineInput Line(decimal qty, decimal price, decimal tax = 20m, QuoteLineRole role = QuoteLineRole.Standard,
        QuoteDiscountKind kind = QuoteDiscountKind.None, decimal discount = 0m, bool selected = false, Guid? parent = null, string? period = null) =>
        new(Guid.NewGuid(), qty, price, tax, role, kind, discount, selected, parent, period);

    [Fact]
    public void A_line_excluded_from_the_document_discount_is_totalled_but_neither_discounted_nor_part_of_the_discount_base()
    {
        // 200 € indirime konu satır + 100 € ek ücret; %10 genel indirim yalnızca 200 €'ya uygulanır (20 €).
        var charge = new QuoteLineInput(Guid.NewGuid(), 1, 100m, 20m, ExcludedFromDocumentDiscount: true);
        var result = QuoteCalculator.Calculate([Line(1, 200m), charge], Exclusive, QuoteDiscountKind.Percent, 10m);

        Assert.Equal(20m, result.DocumentDiscountTotal);
        var chargeResult = result.Lines.Single(l => l.Id == charge.Id);
        Assert.Equal(0m, chargeResult.DocumentDiscountShare);
        Assert.Equal(100m, chargeResult.Net);
        Assert.Equal(280m, result.OneTime.Net); // 180 + 100
        Assert.Equal(336m, result.OneTime.Gross); // %20 vergi
    }

    [Fact]
    public void A_fixed_document_discount_is_limited_by_the_discountable_base_only()
    {
        var charge = new QuoteLineInput(Guid.NewGuid(), 1, 500m, 0m, ExcludedFromDocumentDiscount: true);

        // 100 € satır için 150 € sabit indirim, ek ücret tabanı büyütse de aşılamaz.
        var error = Assert.Throws<PricingException>(() =>
            QuoteCalculator.Calculate([Line(1, 100m, 0m), charge], Exclusive, QuoteDiscountKind.Amount, 150m));

        Assert.Equal(QuoteErrors.DiscountExceedsAmount, error.Code);
    }

    [Fact]
    public void Without_excluded_lines_the_document_discount_allocation_is_unchanged()
    {
        var lines = new[] { Line(1, 100m, 10m), Line(1, 100m, 20m), Line(1, 100m, 0m) };

        var result = QuoteCalculator.Calculate(lines, Exclusive, QuoteDiscountKind.Amount, 10m);

        Assert.Equal(10m, result.Lines.Sum(l => l.DocumentDiscountShare));
        Assert.All(lines, l => Assert.False(l.ExcludedFromDocumentDiscount));
    }

    [Fact]
    public void Line_discount_then_tax_gives_1800_net_and_2160_total()
    {
        var result = QuoteCalculator.Calculate([Line(2, 1000m, 20m, kind: QuoteDiscountKind.Percent, discount: 10m)], Exclusive);

        Assert.Equal(1800m, result.OneTime.Net);
        Assert.Equal(360m, result.OneTime.Tax);
        Assert.Equal(2160m, result.OneTime.Gross);
    }

    [Fact]
    public void Document_discount_is_allocated_and_sums_exactly_with_mixed_tax_rates()
    {
        var lines = new[] { Line(1, 100m, 10m), Line(1, 100m, 20m), Line(1, 100m, 0m) };

        var result = QuoteCalculator.Calculate(lines, Exclusive, QuoteDiscountKind.Amount, 10m);

        Assert.Equal(10m, result.Lines.Sum(l => l.DocumentDiscountShare));
        Assert.Equal(290m, result.OneTime.Net);
        Assert.Equal(3, result.TaxGroups.Count);
        Assert.Equal(result.OneTime.Net, result.TaxGroups.Sum(g => g.Net));
        Assert.Equal(result.OneTime.Gross, result.OneTime.Net + result.OneTime.Tax);
    }

    [Fact]
    public void Rounding_remainder_goes_to_largest_line()
    {
        var lines = new[] { Line(1, 33.33m, 0m), Line(1, 33.33m, 0m), Line(1, 33.34m, 0m) };

        var result = QuoteCalculator.Calculate(lines, Exclusive, QuoteDiscountKind.Amount, 10m);

        Assert.Equal(10m, result.DocumentDiscountTotal);
        Assert.Equal(10m, result.Lines.Sum(l => l.DocumentDiscountShare));
        Assert.Equal(90m, result.OneTime.Net);
    }

    [Fact]
    public void Tax_inclusive_prices_extract_net_from_gross()
    {
        var result = QuoteCalculator.Calculate([Line(1, 120m, 20m)], new QuotePolicy(true));

        Assert.Equal(120m, result.OneTime.Gross);
        Assert.Equal(100m, result.OneTime.Net);
        Assert.Equal(20m, result.OneTime.Tax);
    }

    [Fact]
    public void Unselected_optional_is_excluded_from_main_total_but_reported()
    {
        var result = QuoteCalculator.Calculate([Line(1, 1000m, 0m), Line(1, 500m, 0m, QuoteLineRole.Optional)], Exclusive);

        Assert.Equal(1000m, result.OneTime.Net);
        Assert.Equal(500m, result.OptionalNet);
    }

    [Fact]
    public void Selected_alternative_joins_total()
    {
        var result = QuoteCalculator.Calculate([Line(1, 1000m, 0m), Line(1, 500m, 0m, QuoteLineRole.Alternative, selected: true)], Exclusive);

        Assert.Equal(1500m, result.OneTime.Net);
        Assert.Equal(0m, result.OptionalNet);
    }

    [Fact]
    public void Package_children_are_not_double_counted()
    {
        var package = Line(1, 1000m, 0m);
        var child = Line(2, 300m, 0m, QuoteLineRole.PackageChild, parent: package.Id);

        var result = QuoteCalculator.Calculate([package, child], Exclusive);

        Assert.Equal(1000m, result.OneTime.Net);
    }

    [Fact]
    public void Package_child_needs_valid_parent()
    {
        var ex = Assert.Throws<PricingException>(() => QuoteCalculator.Calculate([Line(1, 10m, 0m, QuoteLineRole.PackageChild)], Exclusive));

        Assert.Equal(QuoteErrors.InvalidParent, ex.Code);
    }

    [Fact]
    public void Recurring_amounts_are_kept_apart_from_one_time()
    {
        var result = QuoteCalculator.Calculate([Line(1, 1000m, 0m), Line(1, 200m, 0m, period: "Monthly")], Exclusive);

        Assert.Equal(1000m, result.OneTime.Net);
        var monthly = Assert.Single(result.Recurring);
        Assert.Equal("Monthly", monthly.Period);
        Assert.Equal(200m, monthly.Net);
    }

    [Theory]
    [InlineData(0, 10, QuoteErrors.InvalidQuantity)]
    [InlineData(-1, 10, QuoteErrors.InvalidQuantity)]
    [InlineData(1, -5, QuoteErrors.NegativePrice)]
    public void Invalid_quantity_or_price_is_rejected(int qty, int price, string code)
    {
        var ex = Assert.Throws<PricingException>(() => QuoteCalculator.Calculate([Line(qty, price)], Exclusive));

        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Excessive_discounts_are_rejected()
    {
        Assert.Equal(QuoteErrors.DiscountExceedsAmount, Assert.Throws<PricingException>(() =>
            QuoteCalculator.Calculate([Line(1, 100m, kind: QuoteDiscountKind.Amount, discount: 101m)], Exclusive)).Code);
        Assert.Equal(QuoteErrors.InvalidDiscount, Assert.Throws<PricingException>(() =>
            QuoteCalculator.Calculate([Line(1, 100m)], Exclusive, QuoteDiscountKind.Percent, 150m)).Code);
    }

    [Fact]
    public void Zero_priced_line_is_allowed_and_totals_stay_zero()
    {
        var result = QuoteCalculator.Calculate([Line(1, 0m, 20m)], Exclusive);

        Assert.Equal(0m, result.OneTime.Gross);
    }

    [Fact]
    public void System_discount_is_taken_first_and_the_manual_percent_applies_to_the_remainder()
    {
        QuoteLineInput line = Line(12, 10m, 0m, kind: QuoteDiscountKind.Percent, discount: 10m) with { SystemDiscount = 6m };

        QuoteCalculation result = QuoteCalculator.Calculate([line], Exclusive, QuoteDiscountKind.Percent, 10m);

        Assert.Equal(120m, result.ListTotal);
        Assert.Equal(17.4m, result.LineDiscountTotal); // 6 + 11,40
        Assert.Equal(10.26m, result.DocumentDiscountTotal); // kalan 102,60 üzerinden
        Assert.Equal(92.34m, result.OneTime.Net);
    }

    [Fact]
    public void System_discount_is_clamped_to_the_line_amount()
    {
        QuoteCalculation high = QuoteCalculator.Calculate([Line(1, 100m, 0m) with { SystemDiscount = 500m }], Exclusive);
        QuoteCalculation low = QuoteCalculator.Calculate([Line(1, 100m, 0m) with { SystemDiscount = -5m }], Exclusive);

        Assert.Equal(0m, high.OneTime.Net);
        Assert.Equal(100m, low.OneTime.Net);
    }

    [Fact]
    public void A_fixed_line_discount_cannot_exceed_the_amount_left_after_the_system_discount()
    {
        QuoteLineInput line = Line(1, 100m, kind: QuoteDiscountKind.Amount, discount: 95m) with { SystemDiscount = 10m };

        PricingException error = Assert.Throws<PricingException>(() => QuoteCalculator.Calculate([line], Exclusive));

        Assert.Equal(QuoteErrors.DiscountExceedsAmount, error.Code);
    }

    [Fact]
    public void A_system_document_discount_comes_after_the_line_discount_and_before_the_manual_document_discount()
    {
        // 6000 + 4000, satırlarda %10 sistem indirimi, 750 sistem belge indirimi, %10 elle belge indirimi.
        QuoteLineInput first = Line(1, 6000m, 20m) with { SystemDiscount = 600m };
        QuoteLineInput second = Line(1, 4000m, 10m) with { SystemDiscount = 400m };

        QuoteCalculation result = QuoteCalculator.Calculate([first, second], Exclusive, QuoteDiscountKind.Percent, 10m, 750m);

        Assert.Equal(1000m, result.LineDiscountTotal);
        Assert.Equal(750m, result.SystemDocumentDiscountTotal);
        Assert.Equal(1575m, result.DocumentDiscountTotal);
        Assert.Equal([450m, 300m], result.Lines.Select(l => l.SystemDocumentShare));
        Assert.Equal([4455m, 2970m], result.Lines.Select(l => l.Net));
        Assert.Equal(7425m, result.OneTime.Net);
        Assert.Equal(result.Lines.Sum(l => l.Tax), result.OneTime.Tax);
    }

    [Fact]
    public void A_system_document_discount_skips_recurring_and_excluded_lines_and_is_clamped_to_what_is_left()
    {
        QuoteLineInput oneTime = Line(1, 100m, 0m);
        QuoteLineInput monthly = Line(1, 500m, 0m, period: "Monthly");
        var charge = new QuoteLineInput(Guid.NewGuid(), 1, 50m, 0m, ExcludedFromDocumentDiscount: true);

        QuoteCalculation result = QuoteCalculator.Calculate([oneTime, monthly, charge], Exclusive, systemDocumentDiscount: 750m);
        QuoteCalculation empty = QuoteCalculator.Calculate([], Exclusive, systemDocumentDiscount: 750m);

        Assert.Equal(100m, result.SystemDocumentDiscountTotal);
        Assert.Equal(50m, result.OneTime.Net);
        Assert.Equal(500m, result.Recurring.Single().Net);
        Assert.Equal(0m, empty.SystemDocumentDiscountTotal);
    }

    [Fact]
    public void A_zero_system_document_discount_changes_nothing_in_tax_included_prices()
    {
        QuoteLineInput[] lines = [Line(3, 33.33m, 20m), Line(1, 10m, 10m)];

        QuoteCalculation before = QuoteCalculator.Calculate(lines, new QuotePolicy(true), QuoteDiscountKind.Amount, 7m);
        QuoteCalculation after = QuoteCalculator.Calculate(lines, new QuotePolicy(true), QuoteDiscountKind.Amount, 7m, 0m);

        Assert.Equal(before.Lines, after.Lines);
        Assert.Equal(before.DocumentDiscountTotal, after.DocumentDiscountTotal);
        Assert.Equal(0m, after.SystemDocumentDiscountTotal);
    }
}
