using Modulix.Modules.Crm.Reporting;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Hedef ölçütü ve kapsam kuralları: tutar/adet ayrımı, ekip kapsamının tahmine kapalı olması, Shared ile modül listelerinin uyumu.</summary>
public class TargetMetricRulesTests
{
    [Theory]
    [InlineData("WonAmount", true)]
    [InlineData("OpenPipelineAmount", true)]
    [InlineData("WonCount", false)]
    [InlineData("CreatedLeadCount", false)]
    [InlineData("ConvertedLeadCount", false)]
    [InlineData("ActivityCount", false)]
    public void IsAmount_marks_only_the_amount_metrics(string metric, bool expected) =>
        Assert.Equal(expected, TargetMetric.IsAmount(metric));

    [Fact]
    public void All_lists_the_six_metrics_and_the_three_scopes()
    {
        Assert.Equal(6, TargetMetric.All.Count);
        Assert.Equal(["Tenant", "Team", "User"], TargetScope.All);
    }

    [Fact]
    public void Forecast_scopes_exclude_team()
    {
        Assert.Equal(["Tenant", "User"], TargetScope.ForecastScopes);
        Assert.DoesNotContain(TargetScope.Team, TargetScope.ForecastScopes);
    }

    [Fact]
    public void Shared_metric_list_matches_the_module_list()
    {
        Assert.Equal(TargetMetric.All.Order(), SalesTargetMetrics.All.Order());
        Assert.All(TargetMetric.All, m => Assert.Equal(TargetMetric.IsAmount(m), SalesTargetMetrics.IsAmount(m)));
    }
}
