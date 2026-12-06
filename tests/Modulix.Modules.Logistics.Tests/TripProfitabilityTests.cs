using Modulix.Modules.Logistics.Domain;
using Xunit;

namespace Modulix.Modules.Logistics.Tests;

public sealed class TripProfitabilityTests
{
    private static readonly Guid CustomerA = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid CustomerB = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    private static TripFinancialInput Input(
        IReadOnlyList<ShipmentFreight>? shipments = null, decimal? settlement = null, string? settlementCurrency = null, IReadOnlyList<CurrencyAmount>? expenses = null) =>
        new(Guid.NewGuid(), settlement, settlementCurrency, shipments ?? [], expenses ?? [], 0, 0);

    [Fact]
    public void Compute_HappyPath_ReturnsMarginAndPercent()
    {
        TripProfit profit = TripProfitability.Compute(Input(
            [new ShipmentFreight(CustomerA, 10000m, "TRY"), new ShipmentFreight(CustomerB, 5000m, "TRY")], 9000m, "TRY", [new CurrencyAmount("TRY", 1000m)]));

        Assert.Equal("TRY", profit.Currency);
        Assert.False(profit.IsMixed);
        Assert.Equal(15000m, profit.Freight);
        Assert.Equal(10000m, profit.Cost);
        Assert.Equal(5000m, profit.Margin);
        Assert.Equal(33.33m, profit.MarginPercent);
    }

    [Fact]
    public void Compute_NoShipments_MarginIsNegativeCostAndPercentNull()
    {
        TripProfit profit = TripProfitability.Compute(Input(expenses: [new CurrencyAmount("TRY", 250m)]));

        Assert.Equal(0m, profit.Freight);
        Assert.Equal(-250m, profit.Margin);
        Assert.Null(profit.MarginPercent);
    }

    [Fact]
    public void Compute_MixedCurrencies_NoMarginAndListsPerCurrency()
    {
        TripProfit profit = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], expenses: [new CurrencyAmount("EUR", 50m)]));

        Assert.True(profit.IsMixed);
        Assert.Null(profit.Currency);
        Assert.Null(profit.Margin);
        Assert.Null(profit.MarginPercent);
        Assert.Equal([new CurrencyAmount("TRY", 1000m)], profit.FreightByCurrency);
        Assert.Equal([new CurrencyAmount("EUR", 50m)], profit.CostByCurrency);
    }

    [Fact]
    public void Compute_ZeroAmountsDoNotCountAsCurrency()
    {
        TripProfit profit = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], 0m, "EUR"));

        Assert.False(profit.IsMixed);
        Assert.Equal("TRY", profit.Currency);
        Assert.Equal(1000m, profit.Margin);
    }

    [Fact]
    public void Compute_NoAmounts_CurrencyAndMarginNull()
    {
        TripProfit profit = TripProfitability.Compute(Input());

        Assert.Null(profit.Currency);
        Assert.False(profit.IsMixed);
        Assert.Null(profit.Margin);
    }

    [Fact]
    public void Compute_RoundsAwayFromZero()
    {
        // 1.005 -> 1.01 (yarım yukarı)
        TripProfit profit = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1.005m, "TRY")]));

        Assert.Equal(1.01m, profit.Freight);
        Assert.Equal(100m, profit.MarginPercent);
    }

    [Fact]
    public void Totals_GroupByCurrency_ExcludesMixedAndNoAmount()
    {
        TripProfit a = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], expenses: [new CurrencyAmount("TRY", 400m)]));
        TripProfit b = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], expenses: [new CurrencyAmount("TRY", 600m)]));
        TripProfit mixed = TripProfitability.Compute(Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], expenses: [new CurrencyAmount("EUR", 5m)]));
        TripProfit none = TripProfitability.Compute(Input());

        List<CurrencyTotal> totals = TripProfitability.Totals([a, b, mixed, none]);

        CurrencyTotal total = Assert.Single(totals);
        Assert.Equal(("TRY", 2, 2000m, 1000m, 1000m, 50m), (total.Currency, total.TripCount, total.Freight, total.Cost, total.Margin, total.MarginPercent));
    }

    [Fact]
    public void ByCustomer_SingleCustomerTripGetsCost_MultiCustomerTripIsUnallocated()
    {
        TripFinancialInput single = Input([new ShipmentFreight(CustomerA, 1000m, "TRY", 2)], expenses: [new CurrencyAmount("TRY", 400m)]);
        TripFinancialInput multi = Input([new ShipmentFreight(CustomerA, 500m, "TRY"), new ShipmentFreight(CustomerB, 700m, "TRY")], expenses: [new CurrencyAmount("TRY", 300m)]);
        List<TripFinancialInput> inputs = [single, multi];
        List<TripProfit> profits = [.. inputs.Select(TripProfitability.Compute)];

        List<CustomerProfit> rows = TripProfitability.ByCustomer(inputs, profits);

        CustomerProfit a = rows.Single(r => r.CustomerPartyId == CustomerA);
        Assert.Equal(1500m, a.Freight);
        Assert.Equal(3, a.ShipmentCount);
        Assert.Equal(1, a.DirectTripCount);
        Assert.Equal(400m, a.DirectCost);
        Assert.Equal(600m, a.DirectMargin);
        Assert.Equal(60m, a.DirectMarginPercent);
        Assert.Equal(1, a.UnallocatedTripCount);

        CustomerProfit b = rows.Single(r => r.CustomerPartyId == CustomerB);
        Assert.Equal(700m, b.Freight);
        Assert.Equal(0, b.DirectTripCount);
        Assert.Null(b.DirectCost);
        Assert.Null(b.DirectMargin);
        Assert.Equal(1, b.UnallocatedTripCount);
    }
}
