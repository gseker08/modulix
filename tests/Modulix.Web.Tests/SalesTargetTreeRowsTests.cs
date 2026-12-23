using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Hedef hiyerarşisi ekranının saf kuralları: düzleştirme, oran, rozetler, ölçüt etiketleri (hesap sunucudadır).</summary>
public class SalesTargetTreeRowsTests
{
    [Fact]
    public void Currency_options_keep_common_codes_first_and_include_tenant_and_stored_values_once()
    {
        Assert.Equal(["TRY", "EUR", "USD", "GBP"], SalesTargetTreeRows.CurrencyOptions("TRY", string.Empty, null));
        Assert.Equal(["TRY", "EUR", "USD", "GBP", "AZN", "CHF"], SalesTargetTreeRows.CurrencyOptions("AZN", " chf ", "usd"));
    }

    private static SalesTargetTreeMetricDto Metric(string metric, decimal? target, decimal? actual, string? warning = null, bool mixed = false) =>
        new(metric, SalesTargetMetrics.IsAmount(metric) ? "TRY" : null, target, null, actual, null, mixed, warning, null);

    private static SalesTargetTreeNodeDto Node(string kind, string? name, IReadOnlyList<SalesTargetTreeNodeDto>? children = null, params SalesTargetTreeMetricDto[] metrics) =>
        new(kind, Guid.NewGuid(), name, metrics, children ?? []);

    [Fact]
    public void ExpectedShare_is_the_expected_open_over_target_and_null_without_either()
    {
        Assert.Equal(25m, SalesTargetTreeRows.ExpectedShare(Metric(SalesTargetMetrics.WonCount, 40, 0) with { ExpectedOpen = 10m }));
        Assert.Null(SalesTargetTreeRows.ExpectedShare(Metric(SalesTargetMetrics.WonCount, 40, 5)));
        Assert.Null(SalesTargetTreeRows.ExpectedShare(Metric(SalesTargetMetrics.WonCount, 0, 5) with { ExpectedOpen = 10m }));
        Assert.Null(SalesTargetTreeRows.ExpectedShare(null));
        Assert.Equal("—", SalesTargetTreeRows.ValueText(SalesTargetMetrics.WonCount, null, null));
    }

    [Fact]
    public void Flatten_hides_children_of_collapsed_nodes()
    {
        var user = Node(SalesTargetTreeNodeKinds.User, "Ayşe");
        var team = Node(SalesTargetTreeNodeKinds.Team, "Kurumsal", [user]);
        var root = Node(SalesTargetTreeNodeKinds.Tenant, "Firma", [team]);

        var open = SalesTargetTreeRows.Flatten(root, new HashSet<string>());
        Assert.Equal([0, 1, 2], open.Select(r => r.Depth));
        Assert.All(open.Where(r => r.HasChildren), r => Assert.True(r.Expanded));

        var collapsed = SalesTargetTreeRows.Flatten(root, new HashSet<string> { open[1].Key });
        Assert.Equal(2, collapsed.Count);
        Assert.False(collapsed[1].Expanded);
        Assert.True(collapsed[1].HasChildren);
    }

    [Theory]
    [InlineData(50, 100, 50)]
    [InlineData(150, 100, 150)]
    public void Attainment_is_actual_over_target(decimal actual, decimal target, decimal expected) =>
        Assert.Equal(expected, SalesTargetTreeRows.Attainment(Metric(SalesTargetMetrics.WonAmount, target, actual)));

    [Fact]
    public void Attainment_is_null_without_target_actual_or_with_zero_target()
    {
        Assert.Null(SalesTargetTreeRows.Attainment(null));
        Assert.Null(SalesTargetTreeRows.Attainment(Metric(SalesTargetMetrics.WonCount, null, 3)));
        Assert.Null(SalesTargetTreeRows.Attainment(Metric(SalesTargetMetrics.WonCount, 10, null)));
        Assert.Null(SalesTargetTreeRows.Attainment(Metric(SalesTargetMetrics.WonCount, 0, 3)));
    }

    [Fact]
    public void Bar_value_is_clamped()
    {
        Assert.Equal(100m, SalesTargetTreeRows.BarValue(150m));
        Assert.Equal(0m, SalesTargetTreeRows.BarValue(-5m));
        Assert.Equal(0m, SalesTargetTreeRows.BarValue(null));
    }

    [Fact]
    public void Row_badges_cover_known_warnings_and_ignore_unknown()
    {
        Assert.Equal(["exceed"], SalesTargetTreeRows.RowBadges(Metric(SalesTargetMetrics.WonAmount, 1, 1, SalesTargetTreeWarnings.ChildrenExceed)));
        Assert.Equal(["short", "mixed"], SalesTargetTreeRows.RowBadges(Metric(SalesTargetMetrics.WonAmount, 1, 1, SalesTargetTreeWarnings.ChildrenShort, mixed: true)));
        Assert.Empty(SalesTargetTreeRows.RowBadges(Metric(SalesTargetMetrics.WonAmount, 1, 1, "FutureWarning")));
        Assert.Empty(SalesTargetTreeRows.RowBadges(null));
    }

    [Fact]
    public void Tree_warnings_map_to_keys_and_unknown_is_null()
    {
        Assert.NotNull(SalesTargetTreeRows.TreeWarningKey("PartialScope"));
        Assert.NotNull(SalesTargetTreeRows.TreeWarningKey("Truncated"));
        Assert.NotNull(SalesTargetTreeRows.TreeWarningKey("IncompleteAmounts"));
        Assert.Null(SalesTargetTreeRows.TreeWarningKey("Other"));
    }

    [Fact]
    public void Every_metric_has_a_label_and_amount_metrics_show_the_currency()
    {
        foreach (string metric in SalesTargetMetrics.All)
        {
            Assert.NotEqual(metric, SalesLabels.Metric(metric));
            Assert.Equal(SalesTargetMetrics.IsAmount(metric), SalesTargetTreeRows.MetricOption(metric, "TRY").EndsWith("(TRY)", StringComparison.Ordinal));
        }

        // Bilinmeyen ölçüt çökmez, ham anahtar gösterilir.
        Assert.Equal("Future", SalesLabels.Metric("Future"));
    }

    [Fact]
    public void Scope_options_include_team_and_form_fields_follow_scope()
    {
        Assert.Contains(SalesLabels.Scopes, s => s.Key == SalesTargetScopes.Team);
        Assert.True(SalesTargetTreeRows.NeedsTeam(SalesTargetScopes.Team));
        Assert.False(SalesTargetTreeRows.NeedsTeam(SalesTargetScopes.User));
        Assert.True(SalesTargetTreeRows.NeedsUser(SalesTargetScopes.User));
        Assert.False(SalesTargetTreeRows.NeedsUser(SalesTargetScopes.Team));
    }

    [Fact]
    public void Count_metrics_show_whole_numbers_and_missing_values_show_a_dash()
    {
        Assert.Equal("—", SalesTargetTreeRows.ValueText(SalesTargetMetrics.WonCount, null, null));
        Assert.DoesNotContain(',', SalesTargetTreeRows.ValueText(SalesTargetMetrics.ActivityCount, 12m, null));
        Assert.Contains("TRY", SalesTargetTreeRows.ValueText(SalesTargetMetrics.OpenPipelineAmount, 1000m, "TRY"));
    }
}
