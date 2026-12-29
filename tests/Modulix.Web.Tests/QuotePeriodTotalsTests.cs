using System.Text.Json;
using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Teklif özetinin döneme bölünmesi: her blokta liste − indirim, aynı bloğun net tutarına eşittir.</summary>
public class QuotePeriodTotalsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static QuoteDto Quote(decimal list, decimal discount, decimal net, string? recurring) =>
        JsonSerializer.Deserialize<QuoteDto>(JsonSerializer.Serialize(new { listTotal = list, discountTotal = discount, netTotal = net, taxTotal = 20m, grossTotal = net + 20m, recurringSummary = recurring }), Json)!;

    private static QuoteLineDto Line(decimal list, decimal discount, decimal share, string? period, bool included = true) =>
        JsonSerializer.Deserialize<QuoteLineDto>(JsonSerializer.Serialize(new { listAmount = list, lineDiscount = discount, documentDiscountShare = share, recurringPeriod = period, included }), Json)!;

    [Fact]
    public void Recurring_lines_leave_the_one_time_list_and_discount()
    {
        QuoteLineDto[] lines = [Line(110m, 10m, 0m, null), Line(300m, 20m, 30m, "Monthly"), Line(999m, 0m, 0m, "Monthly", included: false)];
        var quote = Quote(410m, 60m, 100m, """[{"period":"Monthly","net":250,"tax":50,"gross":300}]""");

        Assert.Equal(new QuotePeriodTotal(null, 110m, 10m, 100m, 20m, 120m), QuotePeriodTotals.OneTime(quote, lines));
        Assert.Equal(new QuotePeriodTotal("Monthly", 300m, 50m, 250m, 50m, 300m), Assert.Single(QuotePeriodTotals.Recurring(quote, lines)));
    }

    [Fact]
    public void Policy_discount_is_split_by_period_and_leaves_the_other_discounts()
    {
        QuoteLineDto monthly = Line(300m, 40m, 10m, "Monthly") with { VolumeDiscount = 15m, PolicyDiscount = 30m };
        QuoteLineDto[] lines = [Line(100m, 19m, 6m, null) with { PolicyDiscount = 15m }, monthly];
        var quote = Quote(400m, 75m, 100m, """[{"period":"Monthly","net":250,"tax":50,"gross":300}]""");

        Assert.Equal((25m, 15m), (QuotePeriodTotals.OneTime(quote, lines).Discount, QuotePeriodTotals.OneTime(quote, lines).Policy));
        Assert.Equal(30m, Assert.Single(QuotePeriodTotals.Recurring(quote, lines)).Policy);
        Assert.Equal(5m, QuotePeriodTotals.OtherDiscount(monthly));
    }

    [Fact]
    public void A_quote_without_recurring_lines_keeps_the_server_totals()
    {
        var quote = Quote(110m, 10m, 100m, null);

        Assert.Equal((110m, 10m), (QuotePeriodTotals.OneTime(quote, [Line(110m, 10m, 0m, null)]).List, QuotePeriodTotals.OneTime(quote, []).Discount));
        Assert.Empty(QuotePeriodTotals.Recurring(quote, []));
    }
}
