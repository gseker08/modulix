using System.Globalization;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Reporting;
using static Modulix.Core.Tests.Reporting.ReportingKit;

namespace Modulix.Core.Tests.Reporting;

public sealed class ReportRelativeDatesTests
{
    private static DateOnly Day(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("today", "2026-12-28", "2026-12-28", "2026-12-28")]
    [InlineData("thisWeek", "2026-12-28", "2026-12-28", "2027-01-03")]   // Pazartesi
    [InlineData("thisWeek", "2027-01-03", "2026-12-28", "2027-01-03")]   // Pazar aynı haftadadır
    [InlineData("thisMonth", "2028-02-10", "2028-02-01", "2028-02-29")]
    [InlineData("thisQuarter", "2026-12-31", "2026-10-01", "2026-12-31")]
    [InlineData("thisQuarter", "2027-01-01", "2027-01-01", "2027-03-31")]
    [InlineData("thisYear", "2026-07-15", "2026-01-01", "2026-12-31")]
    [InlineData("lastMonth", "2027-01-15", "2026-12-01", "2026-12-31")]
    [InlineData("nextMonth", "2026-12-15", "2027-01-01", "2027-01-31")]
    [InlineData("nextMonth", "2028-01-31", "2028-02-01", "2028-02-29")]
    [InlineData("lastDays:1", "2026-12-28", "2026-12-28", "2026-12-28")]
    [InlineData("lastDays:7", "2027-01-03", "2026-12-28", "2027-01-03")]
    [InlineData("nextDays:7", "2026-12-28", "2026-12-28", "2027-01-03")]
    public void Period_bounds_are_inclusive(string expression, string today, string from, string to)
    {
        Assert.True(ReportRelativeDates.TryParse(expression, out var date));

        Assert.Equal((Day(from), Day(to)), ReportRelativeDates.Bounds(date, Day(today)));
    }

    [Fact]
    public void Today_follows_the_tenant_time_zone_around_midnight()
    {
        // UTC 21:30 İstanbul'da ertesi gündür.
        var today = new TenantDay(new DateTimeOffset(2026, 12, 31, 21, 30, 0, TimeSpan.Zero), Istanbul).Today;
        var rows = new[] { Deal(closeDate: "2026-12-31", title: "Eski"), Deal(closeDate: "2027-01-01", title: "Yeni") };
        var spec = ReportRelativeDates.Expand(Spec(columns: ["title"], filters: [new("closeDate", FilterOperator.Relative, "thisYear")]), today);

        var matched = Compute(spec, rows).Matched;

        Assert.Equal("Yeni", Assert.Single(matched).Values["title"]!.GetValue<string>());
    }

    [Fact]
    public void Expanding_replaces_relative_leaves_inside_groups_and_leaves_other_specs_untouched()
    {
        var spec = Spec(filters: [new(string.Empty, FilterOperator.AnyOf, Items: [new("closeDate", FilterOperator.Relative, "today")])]);

        var expanded = ReportRelativeDates.Expand(spec, Day("2026-12-28"));

        Assert.Equal(
            [(FilterOperator.GreaterOrEqual, "2026-12-28"), (FilterOperator.LessOrEqual, "2026-12-28")],
            expanded.Leaves().Select(f => (f.Operator, f.Value!)));
        var flat = Spec(filters: [new("title", FilterOperator.Contains, "a")]);
        Assert.Same(flat, ReportRelativeDates.Expand(flat, Day("2026-12-28")));
    }

    [Theory]
    [InlineData("2026-03-01", -1, "2026-02-28")]
    [InlineData("2026-12-31", 1, "2027-01-01")]
    [InlineData("0001-01-01", -1, "0001-01-01")]
    [InlineData("9999-12-31", 1, "9999-12-31")]
    public void WidenDay_takvimin_ucunda_tasmaz(string value, int days, string expected)
    {
        Assert.Equal(expected, ReportRelativeDates.WidenDay(value, days));
    }
}
