using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Tests;

/// <summary>Kapasite ve doluluk saf kuralları: palet tavanı, en yüksek ölçü, eksik ölçü, boş yüzde, sınır aşımı.</summary>
public class CapacityRulesTests
{
    [Fact]
    public void Pallets_are_rounded_up_per_line()
    {
        var usage = CapacityRules.Usage(
            new CapacityLimits(4, null, null),
            [new CapacityLine(11, null, null, 10), new CapacityLine(1, null, null, 10)]);

        Assert.Equal(3m, usage.Pallets);
        Assert.Equal(75m, usage.Percent);
        Assert.False(usage.MissingMeasure);
    }

    [Fact]
    public void Percent_is_the_highest_defined_measure_and_is_not_capped()
    {
        var usage = CapacityRules.Usage(new CapacityLimits(10, 100, 1), [new CapacityLine(20, 6, 0.01m, 20)]);

        Assert.Equal((1m, 120m, 0.20m), (usage.Pallets, usage.WeightKg, usage.VolumeM3));
        Assert.Equal(120m, usage.Percent);
    }

    [Fact]
    public void Missing_measures_are_flagged_and_uncomputable_measures_are_ignored()
    {
        var partial = CapacityRules.Usage(new CapacityLimits(null, 100, null), [new CapacityLine(10, 2, null, null), new CapacityLine(5, null, null, null)]);
        Assert.Equal((20m, 20m, true), (partial.WeightKg, partial.Percent, partial.MissingMeasure));

        var unknown = CapacityRules.Usage(new CapacityLimits(null, 100, null), [new CapacityLine(10, null, null, null)]);
        Assert.Equal(((decimal?)null, (decimal?)null, true), (unknown.WeightKg, unknown.Percent, unknown.MissingMeasure));
    }

    [Fact]
    public void Empty_location_is_zero_and_location_without_limits_has_no_percent()
    {
        Assert.Equal(0m, CapacityRules.Usage(new CapacityLimits(null, 100, null), []).Percent);
        Assert.Null(CapacityRules.Usage(default, [new CapacityLine(10, 1, 1, 1)]).Percent);
    }

    [Fact]
    public void Facility_total_is_the_highest_of_the_weighted_ratios_over_computable_locations()
    {
        var small = new CapacityLimits(null, 100, null);
        var large = new CapacityLimits(2, 300, null);
        var unmeasured = new CapacityLimits(null, 1000, null);
        (CapacityLimits, CapacityUsage) Row(CapacityLimits limits, params CapacityLine[] lines) => (limits, CapacityRules.Usage(limits, lines));

        // Ağırlık: (100 + 0) / (100 + 300) = %25; palet: 1 / 2 = %50. Ölçüsüz lokasyon ağırlık paydasına girmez.
        var total = CapacityRules.Total(
        [
            Row(small, new CapacityLine(100, 1, null, null)),
            Row(large, new CapacityLine(1, null, null, 5)),
            Row(large with { Pallet = null }),
            Row(unmeasured, new CapacityLine(7, null, null, null)),
        ]);
        Assert.Equal(50m, total);
        Assert.Null(CapacityRules.Total([Row(unmeasured, new CapacityLine(7, null, null, null))]));
        Assert.Null(CapacityRules.Total([]));
    }

    [Fact]
    public void Check_rejects_only_the_exceeded_measures_of_the_incoming_item_and_accepts_equality()
    {
        var limits = new CapacityLimits(1, 100, 1);
        var existing = new CapacityLine(10, 20, 1, 1);
        var incoming = new CapacityLine(10, 1, null, null);

        var check = CapacityRules.Check(limits, incoming, [existing, incoming]);
        Assert.Equal((true, false, true, false), check);

        var equal = new CapacityLine(100, 1, null, null);
        Assert.Equal((true, false, false, false), CapacityRules.Check(limits, equal, [equal]));
        var bulky = new CapacityLine(2, null, 0.5m, null);
        Assert.Equal((true, false, false, false), CapacityRules.Check(limits, bulky, [bulky]));
        var tooBulky = bulky with { Quantity = 3 };
        Assert.Equal((true, false, false, true), CapacityRules.Check(limits, tooBulky, [tooBulky]));
        var unmeasured = new CapacityLine(1000, null, null, null);
        Assert.False(CapacityRules.Check(limits, unmeasured, [existing, unmeasured]).Applies);
    }
}
