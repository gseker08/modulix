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

    private static RouteKey Key(string origin, string destination, string originCountry = "TR", string destinationCountry = "TR") =>
        new(LaneNormalizer.Key(origin), originCountry, LaneNormalizer.Key(destination), destinationCountry);

    private static ShipmentFreight Routed(RouteKey route, decimal amount, string currency, string originCity, string destinationCity, int count = 1) =>
        new(CustomerA, amount, currency, count, route, LaneNormalizer.Normalize(originCity), LaneNormalizer.Normalize(destinationCity));

    private static List<RouteProfit> Routes(params TripFinancialInput[] inputs) =>
        TripProfitability.ByRoute(inputs, [.. inputs.Select(TripProfitability.Compute)]);

    [Fact]
    public void ByRoute_SingleRouteTrip_CostIsDirect()
    {
        RouteKey route = Key("Ankara", "İzmir");
        List<RouteProfit> rows = Routes(Input([Routed(route, 1000m, "TRY", "Ankara", "İzmir", 2)], expenses: [new CurrencyAmount("TRY", 400m)]));

        RouteProfit row = Assert.Single(rows);
        Assert.Equal(2, row.ShipmentCount);
        Assert.Equal(1000m, row.Freight);
        Assert.Equal(1, row.DirectTripCount);
        Assert.Equal(400m, row.DirectCost);
        Assert.Equal(600m, row.DirectMargin);
        Assert.Equal(60m, row.DirectMarginPercent);
        Assert.Equal(0, row.UnallocatedTripCount);
    }

    [Fact]
    public void ByRoute_TwoRouteTrip_IsUnallocatedAndFreightStillCounted()
    {
        RouteKey ab = Key("Ankara", "İzmir");
        RouteKey ac = Key("Ankara", "Bursa");
        List<RouteProfit> rows = Routes(Input([Routed(ab, 500m, "TRY", "Ankara", "İzmir"), Routed(ac, 700m, "TRY", "Ankara", "Bursa")], expenses: [new CurrencyAmount("TRY", 300m)]));

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(0, r.DirectTripCount);
            Assert.Null(r.DirectCost);
            Assert.Null(r.DirectMargin);
            Assert.Equal(1, r.UnallocatedTripCount);
        });
        Assert.Equal(700m, rows[0].Freight);
    }

    [Fact]
    public void ByRoute_MixedCurrencyTrip_AddsNoDirectCost()
    {
        RouteKey route = Key("Ankara", "İzmir");
        List<RouteProfit> rows = Routes(Input([Routed(route, 1000m, "TRY", "Ankara", "İzmir")], expenses: [new CurrencyAmount("EUR", 50m)]));

        RouteProfit row = Assert.Single(rows);
        Assert.Equal(1000m, row.Freight);
        Assert.Equal(0, row.DirectTripCount);
        Assert.Null(row.DirectCost);
    }

    [Fact]
    public void ByRoute_TurkishCaseAndSpacing_MergeIntoOneRoute()
    {
        TripFinancialInput t1 = Input([Routed(Key("Isparta", "İzmir"), 100m, "TRY", "Isparta", "İzmir")]);
        TripFinancialInput t2 = Input([Routed(Key("ısparta", "izmir"), 200m, "TRY", "ısparta", "izmir")]);
        TripFinancialInput t3 = Input([Routed(Key("ANKARA ", "İzmir"), 50m, "TRY", "ANKARA ", "İzmir"), Routed(Key(" ankara", "İzmir"), 25m, "TRY", " ankara", "İzmir")]);

        List<RouteProfit> rows = Routes(t1, t2, t3);

        Assert.Equal(2, rows.Count);
        Assert.Equal(300m, rows.Single(r => r.Route.OriginKey == "ısparta").Freight);
        Assert.Equal(75m, rows.Single(r => r.Route.OriginKey == "ankara").Freight);
    }

    [Fact]
    public void ByRoute_DifferentCountry_IsDifferentRoute()
    {
        List<RouteProfit> rows = Routes(Input(
        [
            Routed(Key("Ankara", "Berlin", "TR", "DE"), 100m, "TRY", "Ankara", "Berlin"),
            Routed(Key("Ankara", "Berlin", "TR", "AT"), 100m, "TRY", "Ankara", "Berlin"),
        ]));

        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void ByRoute_EmptyCity_KeepsShipmentWithEmptyKey()
    {
        List<RouteProfit> rows = Routes(Input([Routed(Key("", "İzmir"), 100m, "TRY", "", "İzmir")]));

        RouteProfit row = Assert.Single(rows);
        Assert.Equal(string.Empty, row.Route.OriginKey);
        Assert.Equal(string.Empty, row.OriginCity);
        Assert.Equal(100m, row.Freight);
    }

    [Fact]
    public void ByRoute_ShipmentWithoutRoute_IsIgnored()
    {
        Assert.Empty(Routes(Input([new ShipmentFreight(CustomerA, 100m, "TRY")])));
    }

    [Fact]
    public void ByRoute_DisplayName_IsOrdinalMinimumRegardlessOfOrder()
    {
        RouteKey route = Key("ankara", "İzmir");
        TripFinancialInput a = Input([Routed(route, 10m, "TRY", "ankara", "İzmir")]);
        TripFinancialInput b = Input([Routed(route, 10m, "TRY", "ANKARA", "İzmir")]);

        Assert.Equal("ANKARA", Routes(a, b).Single().OriginCity);
        Assert.Equal("ANKARA", Routes(b, a).Single().OriginCity);
    }

    [Fact]
    public void LaneMatch_ByRoute_GivesIdOnlyForSingleLaneAndKeepsDirectionAndCountry()
    {
        var single = Guid.NewGuid();
        var route = new RouteKey("konya", "TR", "mersin", "TR");
        var shared = new RouteKey("ankara", "TR", "bursa", "TR");

        Dictionary<RouteKey, RouteLanes> result = LaneMatch.ByRoute([(single, route), (Guid.NewGuid(), shared), (Guid.NewGuid(), shared)]);

        Assert.Equal(new RouteLanes(single, 1), result[route]);
        Assert.Equal(new RouteLanes(null, 2), result[shared]);
        Assert.False(result.ContainsKey(new RouteKey("mersin", "TR", "konya", "TR")));
        Assert.False(result.ContainsKey(route with { DestinationCountry = "BG" }));
    }
    private static TripFinancialInput Shared(params ShipmentFreight[] shipments) => Input(shipments, 900m, "TRY");

    [Fact]
    public void Allocation_TripTypeWinsOverDefault_EmptyTripUsesDefault_ForcedTypeWinsOverTrip()
    {
        ShipmentFreight[] shipments =
        [
            new ShipmentFreight(CustomerA, 600m, "TRY", 1, Key("Ankara", "İzmir"), "Ankara", "İzmir", 100m),
            new ShipmentFreight(CustomerB, 300m, "TRY", 3, Key("Ankara", "Bursa"), "Ankara", "Bursa", 800m),
        ];
        TripFinancialInput own = Shared(shipments) with { Allocation = CostAllocation.Equal };
        TripFinancialInput empty = Shared(shipments);
        List<TripProfit> ownProfit = [TripProfitability.Compute(own)];
        List<TripProfit> emptyProfit = [TripProfitability.Compute(empty)];
        static decimal[] Costs(List<CustomerProfit> rows) => [.. rows.Select(r => r.AllocatedCost!.Value).Order()];

        Assert.Equal([225m, 675m], Costs(TripProfitability.ByCustomer([own], ownProfit, CostAllocation.Freight, useTripAllocation: true)));
        Assert.Equal([300m, 600m], Costs(TripProfitability.ByCustomer([empty], emptyProfit, CostAllocation.Freight, useTripAllocation: true)));
        Assert.Equal([300m, 600m], Costs(TripProfitability.ByCustomer([own], ownProfit, CostAllocation.Freight)));
        Assert.Equal(
            [225m, 675m],
            TripProfitability.ByRoute([own], ownProfit, CostAllocation.Freight, useTripAllocation: true).Select(r => r.AllocatedCost!.Value).Order());
        Assert.Equal(
            [300m, 600m],
            TripProfitability.ByRoute([own], ownProfit, CostAllocation.Freight).Select(r => r.AllocatedCost!.Value).Order());
    }

    private static List<CustomerProfit> Customers(CostAllocation allocation, params TripFinancialInput[] inputs) =>
        TripProfitability.ByCustomer(inputs, [.. inputs.Select(TripProfitability.Compute)], allocation);

    [Theory]
    [InlineData(CostAllocation.Freight, 600, 300)]
    [InlineData(CostAllocation.Weight, 100, 800)]
    [InlineData(CostAllocation.Equal, 225, 675)]
    public void Allocation_SplitsSharedCostByType(CostAllocation allocation, int costA, int costB)
    {
        TripFinancialInput input = Shared(
            new ShipmentFreight(CustomerA, 2000m, "TRY", WeightKg: 1000m),
            new ShipmentFreight(CustomerB, 1000m, "TRY", Count: 3, WeightKg: 8000m));

        List<CustomerProfit> rows = Customers(allocation, input);

        Assert.Equal([costA, costB], rows.Select(r => r.AllocatedCost));
        Assert.Equal([2000m, 1000m], rows.Select(r => r.AllocatedFreight));
        Assert.Equal([2000m - costA, 1000m - costB], rows.Select(r => r.TotalMargin));
        Assert.All(rows, r => Assert.Equal((1, 0, 0), (r.AllocatedTripCount, r.UnallocatedTripCount, r.DirectTripCount)));
        Assert.All(rows, r => Assert.Null(r.DirectMargin));
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.02)]
    [InlineData(0.05)]
    [InlineData(100)]
    public void Allocate_SharesAreNonNegativeAndSumToCost(double amount)
    {
        decimal cost = (decimal)amount;

        List<decimal> shares = TripProfitability.Allocate(cost, [1m, 1m, 1m, 1m, 1m, 1m])!;

        Assert.Equal(cost, shares.Sum());
        Assert.All(shares, s => Assert.True(s >= 0m));
    }

    [Fact]
    public void Allocate_NegativeCostOrWeightIsNotAllocated()
    {
        Assert.Null(TripProfitability.Allocate(-10m, [1m, 1m]));
        Assert.Null(TripProfitability.Allocate(10m, [3m, -1m]));
    }

    [Fact]
    public void Allocate_RemainderGoesToLargestShareThenFirst()
    {
        Assert.Equal([33.34m, 33.33m, 33.33m], TripProfitability.Allocate(100m, [1m, 1m, 1m]));
        Assert.Equal([33.33m, 66.67m], TripProfitability.Allocate(100m, [1m, 2m]));
        Assert.Null(TripProfitability.Allocate(100m, [0m, 0m]));
    }

    [Fact]
    public void Allocation_DoesNotDependOnInputOrder()
    {
        ShipmentFreight a = new(CustomerA, 100m, "TRY");
        ShipmentFreight b = new(CustomerB, 100m, "TRY");

        List<CustomerProfit> first = Customers(CostAllocation.Equal, Input([a, b], 0.01m, "TRY"));
        List<CustomerProfit> second = Customers(CostAllocation.Equal, Input([b, a], 0.01m, "TRY"));

        Assert.Equal(first, second);
        Assert.Equal([0.01m, 0m], first.Select(r => r.AllocatedCost));
    }

    [Fact]
    public void Allocation_NotPossibleTripsStayUnallocated()
    {
        ShipmentFreight a = new(CustomerA, 100m, "TRY", WeightKg: 10m);
        ShipmentFreight b = new(CustomerB, 100m, "TRY", WeightKg: 10m);

        (CostAllocation Allocation, TripFinancialInput Input)[] cases =
        [
            (CostAllocation.Weight, Shared(a, b with { WeightKg = 0m })),
            (CostAllocation.Weight, Shared(a, b with { HasMissingWeight = true })),
            (CostAllocation.Freight, Shared(a with { Amount = 0m }, b with { Amount = 0m })),
            (CostAllocation.Equal, Input([a, b], 900m, "EUR")),
            (CostAllocation.Equal, Shared(a, b) with { UnpricedShipmentCount = 1 }),
        ];

        foreach ((CostAllocation allocation, TripFinancialInput input) in cases)
        {
            List<CustomerProfit> rows = Customers(allocation, input);

            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.Equal((0, 1), (r.AllocatedTripCount, r.UnallocatedTripCount)));
            Assert.All(rows, r => Assert.True(r.AllocatedCost is null && r.AllocatedFreight is null && r.TotalMargin is null && r.TotalMarginPercent is null));
        }
    }

    [Fact]
    public void Allocation_SharedTripWithoutCostIsAllocatedAsZero()
    {
        List<CustomerProfit> rows = Customers(
            CostAllocation.Equal, Input([new ShipmentFreight(CustomerA, 100m, "TRY"), new ShipmentFreight(CustomerB, 50m, "TRY")]));

        Assert.All(rows, r => Assert.Equal((1, 0m, 100m), (r.AllocatedTripCount, r.AllocatedCost!.Value, r.TotalMarginPercent!.Value)));
    }

    [Fact]
    public void Allocation_TotalsAddDirectAndAllocatedTrips()
    {
        TripFinancialInput direct = Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], 400m, "TRY");
        TripFinancialInput shared = Shared(new ShipmentFreight(CustomerA, 1000m, "TRY"), new ShipmentFreight(CustomerB, 1000m, "TRY"));

        CustomerProfit row = Customers(CostAllocation.Equal, direct, shared)[0];

        Assert.Equal((1, 400m, 600m, 1, 1000m, 450m), (row.DirectTripCount, row.DirectCost, row.DirectMargin, row.AllocatedTripCount, row.AllocatedFreight, row.AllocatedCost));
        Assert.Equal((1150m, 57.5m), (row.TotalMargin, row.TotalMarginPercent));
    }

    [Fact]
    public void Allocation_NoneKeepsDirectValuesAndCountsSharedTrips()
    {
        TripFinancialInput direct = Input([new ShipmentFreight(CustomerA, 1000m, "TRY")], 400m, "TRY");
        TripFinancialInput shared = Shared(new ShipmentFreight(CustomerA, 1000m, "TRY"), new ShipmentFreight(CustomerB, 1000m, "TRY"));

        List<CustomerProfit> rows = Customers(CostAllocation.None, direct, shared);

        Assert.Equal((2, 2000m, 1, 400m, 600m, 60m, 1), (rows[0].ShipmentCount, rows[0].Freight, rows[0].DirectTripCount, rows[0].DirectCost, rows[0].DirectMargin, rows[0].DirectMarginPercent, rows[0].UnallocatedTripCount));
        Assert.Equal((0, (decimal?)null, (decimal?)600m), (rows[0].AllocatedTripCount, rows[0].AllocatedCost, rows[0].TotalMargin));
        Assert.Equal((1, (decimal?)null), (rows[1].UnallocatedTripCount, rows[1].TotalMargin));
    }

    [Fact]
    public void Allocation_ByRouteSplitsSharedCost()
    {
        RouteKey bursa = new("ankara", "TR", "bursa", "TR");
        RouteKey izmir = new("ankara", "TR", "izmir", "TR");
        TripFinancialInput input = Shared(
            new ShipmentFreight(CustomerA, 1000m, "TRY", Route: izmir), new ShipmentFreight(CustomerA, 2000m, "TRY", Route: bursa));

        List<RouteProfit> rows = TripProfitability.ByRoute([input], [TripProfitability.Compute(input)], CostAllocation.Freight);

        Assert.Equal([(bursa, 600m, 1400m), (izmir, 300m, 700m)], rows.Select(r => (r.Route, r.AllocatedCost!.Value, r.TotalMargin!.Value)));
        Assert.All(rows, r => Assert.Equal((1, 0), (r.AllocatedTripCount, r.UnallocatedTripCount)));
    }
}
