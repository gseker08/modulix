using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Orders.Lifecycle;

namespace Modulix.Modules.Orders.Tests;

/// <summary>ADR-0023: tekliften sipariş kalemi hesabı (tam ve kısmi dönüşüm, kalan miktar, kuruş farkı).</summary>
public class OrderConversionPlannerTests
{
    private static AcceptedQuoteLine Line(string name, decimal quantity, decimal net, decimal tax, Guid? key = null) =>
        new(key ?? Guid.NewGuid(), 1, "KOD", name, null, quantity, "adet", quantity == 0 ? 0 : net / quantity, 20m, net, tax, net + tax, null);

    private static IReadOnlyDictionary<Guid, ConsumptionState> Empty { get; } = new Dictionary<Guid, ConsumptionState>();

    [Fact]
    public void Full_conversion_takes_every_line_with_its_whole_quantity_and_amounts()
    {
        var a = Line("Kurulum", 2m, 2000m, 400m);
        var b = Line("Destek", 1m, 500m, 100m);

        var plan = OrderConversionPlanner.Plan([a, b], ConversionMode.Full, null, Empty);

        Assert.True(plan.IsSuccess);
        Assert.Equal([2m, 1m], plan.Lines.Select(l => l.Quantity));
        Assert.Equal([2000m, 500m], plan.Lines.Select(l => l.Net));
        Assert.Equal([400m, 100m], plan.Lines.Select(l => l.Tax));
        Assert.Equal(3000m, plan.Lines.Sum(l => l.Gross));
    }

    [Fact]
    public void Full_conversion_is_a_conflict_when_any_line_was_already_converted()
    {
        var a = Line("Kurulum", 2m, 2000m, 400m);
        var ledger = new Dictionary<Guid, ConsumptionState> { [a.StableKey] = new(2m, 2000m, 400m, 1m, 1000m, 200m) };

        var plan = OrderConversionPlanner.Plan([a], ConversionMode.Full, null, ledger);

        Assert.Equal(PlanErrorKind.Conflict, plan.Error);
    }

    [Fact]
    public void Full_conversion_does_not_accept_quantities_and_unknown_mode_is_invalid()
    {
        var a = Line("Kurulum", 2m, 2000m, 400m);

        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Full, [new(a.StableKey, 1m)], Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], "Weird", null, Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([], ConversionMode.Full, null, Empty).Error);
    }

    [Fact]
    public void Partial_conversion_takes_the_requested_quantity_with_proportional_amounts()
    {
        var a = Line("Kurulum", 4m, 4000m, 800m);

        var plan = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m)], Empty);

        Assert.True(plan.IsSuccess);
        var planned = Assert.Single(plan.Lines);
        Assert.Equal((1m, 1000m, 200m, 1200m), (planned.Quantity, planned.Net, planned.Tax, planned.Gross));
    }

    [Fact]
    public void Partial_conversion_cannot_exceed_the_accepted_quantity_even_across_orders()
    {
        var a = Line("Kurulum", 4m, 4000m, 800m);
        var ledger = new Dictionary<Guid, ConsumptionState> { [a.StableKey] = new(4m, 4000m, 800m, 3m, 3000m, 600m) };

        var over = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 2m)], ledger);
        var exact = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m)], ledger);

        Assert.Equal(PlanErrorKind.Conflict, over.Error);
        Assert.True(exact.IsSuccess);
    }

    [Fact]
    public void Last_remaining_quantity_closes_the_line_without_a_cent_difference()
    {
        var a = Line("Hizmet", 3m, 100m, 20m);

        // 100 / 3 → 33,33 + 33,33 + 33,34; vergi 20 / 3 → 6,67 + 6,67 + 6,66. Toplam her zaman kabul edilen tutardır.
        var first = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m)], Empty).Lines.Single();
        var ledger = new Dictionary<Guid, ConsumptionState> { [a.StableKey] = new(3m, 100m, 20m, 1m, first.Net, first.Tax) };
        var second = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m)], ledger).Lines.Single();
        ledger[a.StableKey] = new(3m, 100m, 20m, 2m, first.Net + second.Net, first.Tax + second.Tax);
        var third = OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m)], ledger).Lines.Single();

        Assert.Equal(100m, first.Net + second.Net + third.Net);
        Assert.Equal(20m, first.Tax + second.Tax + third.Tax);
        Assert.Equal(33.34m, third.Net);
    }

    [Fact]
    public void Partial_conversion_rejects_empty_duplicate_unknown_and_non_positive_requests()
    {
        var a = Line("Kurulum", 4m, 4000m, 800m);

        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Partial, null, Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 1m), new(a.StableKey, 1m)], Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(Guid.NewGuid(), 1m)], Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, 0m)], Empty).Error);
        Assert.Equal(PlanErrorKind.Invalid, OrderConversionPlanner.Plan([a], ConversionMode.Partial, [new(a.StableKey, -1m)], Empty).Error);
    }

    private static AcceptedQuoteLine Component(AcceptedQuoteLine package, decimal quantity) =>
        Line("Bileşen", quantity, 0m, 0m) with { IsPackageComponent = true, ParentStableKey = package.StableKey };

    private static Dictionary<Guid, ConsumptionState> Apply(Dictionary<Guid, ConsumptionState> ledger, ConversionPlan plan)
    {
        foreach (var planned in plan.Lines)
        {
            var state = ledger.TryGetValue(planned.Source.StableKey, out var s) ? s : ConsumptionState.For(planned.Source);
            ledger[planned.Source.StableKey] = state with
            {
                ConvertedQuantity = state.ConvertedQuantity + planned.Quantity,
                ConvertedNet = state.ConvertedNet + planned.Net,
                ConvertedTax = state.ConvertedTax + planned.Tax,
            };
        }

        return ledger;
    }

    [Fact]
    public void Full_conversion_takes_package_components_without_amounts()
    {
        var package = Line("Paket", 2m, 2000m, 400m);
        var component = Component(package, 10m);

        var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Full, null, Empty);

        Assert.Equal([2m, 10m], plan.Lines.Select(l => l.Quantity));
        Assert.Equal(2400m, plan.Lines.Sum(l => l.Gross));
    }

    [Theory]
    [InlineData(10, 20)]
    [InlineData(10, 10)]
    public void Partial_conversions_derive_component_quantities_that_add_up_to_the_accepted_quantity(int packages, int components)
    {
        var package = Line("Paket", packages, 1000m, 200m);
        var component = Component(package, components / 1m);
        var ledger = new Dictionary<Guid, ConsumptionState>();
        var taken = new List<decimal>();
        foreach (var quantity in new[] { 3m, 3m, 4m })
        {
            var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Partial, [new(package.StableKey, quantity)], ledger);
            taken.Add(plan.Lines.Single(l => l.Source.IsPackageComponent).Quantity);
            Apply(ledger, plan);
        }

        Assert.Equal([3m * components / packages, 3m * components / packages, 4m * components / packages], taken);
        Assert.Equal(components, taken.Sum());
    }

    [Fact]
    public void Fractional_component_ratios_still_total_the_accepted_quantity()
    {
        var package = Line("Paket", 3m, 300m, 60m);
        var component = Component(package, 1m);
        var ledger = new Dictionary<Guid, ConsumptionState>();
        var total = 0m;
        for (var i = 0; i < 3; i++)
        {
            var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Partial, [new(package.StableKey, 1m)], ledger);
            total += plan.Lines.Single(l => l.Source.IsPackageComponent).Quantity;
            Apply(ledger, plan);
        }

        Assert.Equal(1m, total);
    }

    [Fact]
    public void Requesting_a_component_directly_is_invalid()
    {
        var package = Line("Paket", 2m, 200m, 40m);
        var component = Component(package, 4m);

        var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Partial, [new(component.StableKey, 1m)], Empty);

        Assert.Equal(PlanErrorKind.Invalid, plan.Error);
        Assert.Empty(plan.Lines);
    }

    [Fact]
    public void Earlier_orders_without_components_only_get_the_components_of_the_newly_taken_quantity()
    {
        var package = Line("Paket", 10m, 1000m, 200m);
        var component = Component(package, 20m);
        var ledger = new Dictionary<Guid, ConsumptionState> { [package.StableKey] = new(10m, 1000m, 200m, 4m, 400m, 80m) };

        var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Partial, [new(package.StableKey, 6m)], ledger);

        Assert.Equal(12m, plan.Lines.Single(l => l.Source.IsPackageComponent).Quantity);
    }

    [Fact]
    public void A_component_with_no_quantity_left_is_not_written()
    {
        var package = Line("Paket", 2m, 200m, 40m);
        var component = Component(package, 4m);
        var ledger = new Dictionary<Guid, ConsumptionState> { [component.StableKey] = new(4m, 0m, 0m, 4m, 0m, 0m) };

        var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Full, null, ledger);

        Assert.True(plan.IsSuccess);
        Assert.Equal(package.StableKey, Assert.Single(plan.Lines).Source.StableKey);
    }

    [Fact]
    public void A_quote_taken_fully_before_components_existed_stays_taken()
    {
        // Eski kayıt: paket tamamen dönüştürülmüş, defterde bileşen yok. Bileşen artığı tam dönüşümü yeniden açmaz.
        var package = Line("Paket", 10m, 1000m, 200m);
        var component = Component(package, 20m);
        var ledger = new Dictionary<Guid, ConsumptionState> { [package.StableKey] = new(10m, 1000m, 200m, 10m, 1000m, 200m) };

        var plan = OrderConversionPlanner.Plan([package, component], ConversionMode.Full, null, ledger);

        Assert.Equal(PlanErrorKind.Conflict, plan.Error);
    }
}

public class OrderRulesTests
{
    [Theory]
    [InlineData(OrderStatus.Draft, true)]
    [InlineData(OrderStatus.PendingApproval, false)]
    [InlineData(OrderStatus.Approved, false)]
    [InlineData(OrderStatus.Cancelled, false)]
    [InlineData(OrderStatus.Closed, false)]
    public void Commercial_fields_are_editable_only_in_draft(string status, bool allowed)
    {
        var result = OrderRules.CanEditContent(status);

        Assert.Equal(allowed, result.Allowed);
        Assert.Equal(allowed, result.Message is null);
    }
}
