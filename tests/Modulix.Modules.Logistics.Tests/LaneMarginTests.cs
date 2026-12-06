using Modulix.Modules.Logistics.Domain;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Güzergâh tarifesi marj hesabı ve tarife seçimi (saf; veritabanı gerektirmez).</summary>
public class LaneMarginTests
{
    private static RateValue Rate(decimal amount, string currency = "TRY", string unit = LaneRateUnits.Trip,
        string from = "2026-01-01", string? to = null, bool active = true) =>
        new(Guid.NewGuid(), DateOnly.Parse(from), to is null ? null : DateOnly.Parse(to), amount, currency, unit, active);

    [Fact]
    public void Margin_and_percent_are_computed()
    {
        (decimal? margin, decimal? percent, string? reason) = LaneMargin.Compute(Rate(1000m), Rate(800m));

        Assert.Equal(200.00m, margin);
        Assert.Equal(20.00m, percent);
        Assert.Null(reason);
    }

    [Fact]
    public void Negative_margin_is_returned()
    {
        (decimal? margin, decimal? percent, string? reason) = LaneMargin.Compute(Rate(800m), Rate(1000m));

        Assert.Equal(-200.00m, margin);
        Assert.Equal(-25.00m, percent);
        Assert.Null(reason);
    }

    [Fact]
    public void Rounding_is_away_from_zero()
    {
        // 666.66 / 999.99 * 100 = 66.6666... -> 66.67
        (decimal? margin, decimal? percent, _) = LaneMargin.Compute(Rate(999.99m), Rate(333.33m));
        Assert.Equal(666.66m, margin);
        Assert.Equal(66.67m, percent);

        // 1 / 32 * 100 = 3.125 tam orta nokta: AwayFromZero 3.13 (bankacı yuvarlaması 3.12 verirdi)
        (_, decimal? mid, _) = LaneMargin.Compute(Rate(32m), Rate(31m));
        Assert.Equal(3.13m, mid);

        // -1 / 32 * 100 = -3.125 -> -3.13
        (_, decimal? negMid, _) = LaneMargin.Compute(Rate(32m), Rate(33m));
        Assert.Equal(-3.13m, negMid);
    }

    [Fact]
    public void Reasons_follow_priority()
    {
        Assert.Equal(LaneMarginReasons.NoSale, LaneMargin.Compute(null, null).Reason);
        Assert.Equal(LaneMarginReasons.NoSale, LaneMargin.Compute(null, Rate(1m)).Reason);
        Assert.Equal(LaneMarginReasons.NoCost, LaneMargin.Compute(Rate(1m), null).Reason);
        Assert.Equal(LaneMarginReasons.CurrencyMismatch, LaneMargin.Compute(Rate(1m, "TRY"), Rate(1m, "EUR")).Reason);
        Assert.Equal(LaneMarginReasons.UnitMismatch, LaneMargin.Compute(Rate(1m, unit: LaneRateUnits.Trip), Rate(1m, unit: LaneRateUnits.Ton)).Reason);

        // para birimi ve birim birlikte farklıysa para birimi önce gelir
        Assert.Equal(LaneMarginReasons.CurrencyMismatch,
            LaneMargin.Compute(Rate(1m, "TRY", LaneRateUnits.Trip), Rate(1m, "EUR", LaneRateUnits.Ton)).Reason);
    }

    [Fact]
    public void Failed_compute_has_no_values()
    {
        (decimal? margin, decimal? percent, _) = LaneMargin.Compute(Rate(1m), null);

        Assert.Null(margin);
        Assert.Null(percent);
    }

    [Fact]
    public void Resolver_includes_boundary_days()
    {
        RateValue rate = Rate(10m, from: "2026-03-01", to: "2026-03-31");

        Assert.Equal(rate.Id, LaneRateResolver.Current([rate], new DateOnly(2026, 3, 1))?.Id);
        Assert.Equal(rate.Id, LaneRateResolver.Current([rate], new DateOnly(2026, 3, 31))?.Id);
        Assert.Null(LaneRateResolver.Current([rate], new DateOnly(2026, 2, 28)));
        Assert.Null(LaneRateResolver.Current([rate], new DateOnly(2026, 4, 1)));
    }

    [Fact]
    public void Resolver_open_ended_expired_and_inactive()
    {
        RateValue open = Rate(10m, from: "2026-01-01");
        RateValue expired = Rate(10m, from: "2025-01-01", to: "2025-12-31");
        RateValue inactive = Rate(10m, from: "2026-01-01", active: false);
        DateOnly day = new(2030, 6, 1);

        Assert.Equal(open.Id, LaneRateResolver.Current([open], day)?.Id);
        Assert.Null(LaneRateResolver.Current([expired], new DateOnly(2026, 6, 1)));
        Assert.Null(LaneRateResolver.Current([inactive], new DateOnly(2026, 6, 1)));
        Assert.Null(LaneRateResolver.Current([], day));
    }

    [Fact]
    public void Resolver_picks_latest_valid_from_when_ambiguous()
    {
        RateValue older = Rate(10m, from: "2026-01-01");
        RateValue newer = Rate(20m, from: "2026-02-01");

        Assert.Equal(newer.Id, LaneRateResolver.Current([older, newer], new DateOnly(2026, 3, 1))?.Id);
        Assert.Equal(newer.Id, LaneRateResolver.Current([newer, older], new DateOnly(2026, 3, 1))?.Id);
    }

    [Fact]
    public void Overlaps_consecutive_days_do_not_overlap()
    {
        Assert.False(LaneRateResolver.Overlaps(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 1), null));
        Assert.False(LaneRateResolver.Overlaps(new DateOnly(2027, 1, 1), null, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)));
    }

    [Fact]
    public void Overlaps_same_day_and_open_ended()
    {
        Assert.True(LaneRateResolver.Overlaps(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 31), new DateOnly(2027, 6, 1)));
        Assert.True(LaneRateResolver.Overlaps(new DateOnly(2026, 1, 1), null, new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2)));
        Assert.True(LaneRateResolver.Overlaps(new DateOnly(2026, 1, 1), null, new DateOnly(2020, 1, 1), null));
        Assert.True(LaneRateResolver.Overlaps(new DateOnly(2026, 5, 5), new DateOnly(2026, 5, 5), new DateOnly(2026, 5, 5), new DateOnly(2026, 5, 5)));
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("0.01", true)]
    [InlineData("12.5", true)]
    [InlineData("1000.00", true)]
    [InlineData("1.234", false)]
    [InlineData("1000000000000", true)]
    [InlineData("1000000000000.01", false)]
    public void IsValidAmount_checks_range_and_scale(string text, bool expected)
    {
        Assert.Equal(expected, LaneRateRules.IsValidAmount(decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Order_sorts_by_margin_descending_with_uncomputable_last_and_stable()
    {
        (string Name, decimal? Margin)[] rows =
        [
            ("none1", null),
            ("low", 10m),
            ("high", 50m),
            ("tie1", 20m),
            ("none2", null),
            ("tie2", 20m),
            ("neg", -5m),
        ];

        List<string> ordered = [.. LaneMargin.Order(rows, r => r.Margin).Select(r => r.Name)];

        Assert.Equal(["high", "tie1", "tie2", "low", "neg", "none1", "none2"], ordered);
    }

    [Fact]
    public void Units_list_contains_all_keys()
    {
        Assert.Equal([LaneRateUnits.Trip, LaneRateUnits.Ton, LaneRateUnits.Pallet], LaneRateUnits.All);
    }
}
