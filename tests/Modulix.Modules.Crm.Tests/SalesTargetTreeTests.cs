using Modulix.Modules.Crm.Reporting;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Hedef ağacı (saf hesap): üst hedef kendi değeri, alt toplam gösterilir, aşım/altında kalma uyarısı, para birimi karışımı, Ekipsiz ve silinmiş ekip düğümleri.</summary>
public class SalesTargetTreeTests
{
    private static readonly ReportPeriod Period = new(PeriodKind.Month, new DateOnly(2033, 1, 1), new DateOnly(2033, 2, 1), "Ocak 2033");
    private static readonly DateOnly Start = new(2033, 1, 1);
    private static readonly DateOnly End = new(2033, 1, 31);
    private static readonly Guid TeamA = Guid.NewGuid();
    private static readonly Guid TeamB = Guid.NewGuid();
    private static readonly Guid Ali = Guid.NewGuid();
    private static readonly Guid Veli = Guid.NewGuid();
    private static readonly Guid Solo = Guid.NewGuid();

    private static TreeTarget Tenant(string metric, string? currency, decimal value) => new(metric, "Tenant", null, null, currency, Start, End, value);

    private static TreeTarget Team(Guid team, string metric, string? currency, decimal value) => new(metric, "Team", null, team, currency, Start, End, value);

    private static TreeTarget User(Guid user, string metric, string? currency, decimal value) => new(metric, "User", user, null, currency, Start, End, value);

    private static TreeNode Build(
        IReadOnlyList<TreeTarget> targets, IReadOnlyDictionary<Guid, string>? teams = null, IReadOnlyDictionary<Guid, Guid>? userTeams = null,
        IReadOnlyDictionary<string, MetricActuals>? actuals = null, IReadOnlyDictionary<string, MetricActuals>? expected = null) =>
        SalesTargetTree.Build(new TreeInput(
            Period, "TRY", targets, teams ?? new Dictionary<Guid, string> { [TeamA] = "Alfa", [TeamB] = "Beta" },
            userTeams ?? new Dictionary<Guid, Guid> { [Ali] = TeamA, [Veli] = TeamA },
            new Dictionary<Guid, string> { [Ali] = "Ali", [Veli] = "Veli", [Solo] = "Solo" }, actuals ?? new Dictionary<string, MetricActuals>()) { Expected = expected ?? new Dictionary<string, MetricActuals>() });

    private static TreeMetric Only(TreeNode node, string metric, string? currency = null) => Assert.Single(node.Metrics, m => m.Metric == metric && m.Currency == currency);

    [Fact]
    public void ExpectedOpen_sums_up_the_tree_for_won_metrics_and_stays_null_for_other_metrics()
    {
        var targets = new[] { Tenant("WonAmount", "TRY", 1000m), Team(TeamA, "WonAmount", "TRY", 600m), Tenant("WonCount", null, 10m), Tenant("OpenPipelineAmount", "TRY", 500m) };
        var actuals = new Dictionary<string, MetricActuals> { ["WonAmount"] = new(new Dictionary<Guid, decimal> { [Ali] = 100m, [Veli] = 50m }, 150m) };
        var expected = new Dictionary<string, MetricActuals>
        {
            ["WonAmount"] = new(new Dictionary<Guid, decimal> { [Ali] = 30m, [Veli] = 20m }, 50m),
            ["OpenPipelineAmount"] = new(new Dictionary<Guid, decimal> { [Ali] = 999m }, 999m),
        };

        var root = Build(targets, actuals: actuals, expected: expected);

        Assert.Equal(50m, Only(root, "WonAmount", "TRY").ExpectedOpen);
        Assert.Equal(50m, Only(Assert.Single(root.Children), "WonAmount", "TRY").ExpectedOpen);
        Assert.Equal([30m, 20m], Assert.Single(root.Children).Children.Select(c => Only(c, "WonAmount", "TRY").ExpectedOpen));
        Assert.Null(Only(root, "WonCount").ExpectedOpen);
        Assert.Null(Only(root, "OpenPipelineAmount", "TRY").ExpectedOpen);
    }

    [Fact]
    public void Tenant_team_and_user_targets_form_the_tree_with_own_values_and_child_totals()
    {
        var root = Build([
            Tenant("WonCount", null, 100m), Team(TeamA, "WonCount", null, 60m), User(Ali, "WonCount", null, 25m), User(Veli, "WonCount", null, 35m)]);

        Assert.Equal("Tenant", root.Kind);
        var team = Assert.Single(root.Children);
        Assert.Equal(("Team", "Alfa"), (team.Kind, team.Name));
        Assert.Equal(["Ali", "Veli"], team.Children.Select(c => c.Name));

        var rootRow = Only(root, "WonCount");
        Assert.Equal((100m, 60m), (rootRow.Target, rootRow.ChildTotal));
        Assert.Equal("ChildrenShort", rootRow.Warning);
        Assert.Equal(40m, rootRow.Difference);

        var teamRow = Only(team, "WonCount");
        Assert.Equal((60m, 60m), (teamRow.Target, teamRow.ChildTotal));
        Assert.Null(teamRow.Warning);
    }

    [Fact]
    public void Children_above_the_parent_warn_about_the_excess_without_changing_the_parent_value()
    {
        var root = Build([Team(TeamA, "WonCount", null, 50m), User(Ali, "WonCount", null, 40m), User(Veli, "WonCount", null, 30m)]);

        var row = Only(Assert.Single(root.Children), "WonCount");
        Assert.Equal(50m, row.Target);
        Assert.Equal(70m, row.ChildTotal);
        Assert.Equal(("ChildrenExceed", 20m), (row.Warning, row.Difference));
    }

    [Fact]
    public void A_parent_without_its_own_target_contributes_its_child_total_upwards()
    {
        var root = Build([Tenant("WonCount", null, 50m), User(Ali, "WonCount", null, 10m), User(Veli, "WonCount", null, 15m)]);

        var team = Assert.Single(root.Children);
        var teamRow = Only(team, "WonCount");
        Assert.Null(teamRow.Target);
        Assert.Equal(25m, teamRow.ChildTotal);
        Assert.Null(teamRow.Warning);
        Assert.Equal(25m, Only(root, "WonCount").ChildTotal);
    }

    [Fact]
    public void Different_currencies_are_not_added_and_the_mixed_flag_is_set()
    {
        var root = Build([
            Tenant("WonAmount", "TRY", 1_000m), Team(TeamA, "WonAmount", "TRY", 400m), Team(TeamB, "WonAmount", "USD", 50m)]);

        var tryRow = Only(root, "WonAmount", "TRY");
        Assert.Equal(400m, tryRow.ChildTotal);
        Assert.True(tryRow.ChildrenMixedCurrency);
        Assert.Equal("ChildrenShort", tryRow.Warning);
        Assert.Null(Only(root, "WonAmount", "USD").Target);
    }

    [Fact]
    public void Amount_actuals_are_shown_only_in_the_reporting_currency()
    {
        var actuals = new Dictionary<string, MetricActuals> { ["WonAmount"] = new(new Dictionary<Guid, decimal> { [Ali] = 70m }, 70m) };
        var root = Build([Tenant("WonAmount", "TRY", 100m), Tenant("WonAmount", "USD", 10m)], actuals: actuals);

        Assert.Equal(70m, Only(root, "WonAmount", "TRY").Actual);
        Assert.Null(Only(root, "WonAmount", "USD").Actual);
    }

    [Fact]
    public void Team_actual_is_the_sum_of_its_members_and_the_tenant_total_includes_ownerless_records()
    {
        var actuals = new Dictionary<string, MetricActuals>
        {
            ["ActivityCount"] = new(new Dictionary<Guid, decimal> { [Ali] = 3m, [Veli] = 4m, [Solo] = 2m }, 12m),
        };
        var root = Build([Tenant("ActivityCount", null, 20m), Team(TeamA, "ActivityCount", null, 10m)], actuals: actuals);

        Assert.Equal(12m, Only(root, "ActivityCount").Actual);
        var team = root.Children.Single(c => c.Kind == "Team");
        Assert.Equal(7m, Only(team, "ActivityCount").Actual);
        Assert.Equal(2m, Only(root.Children.Single(c => c.Kind == "Unteamed"), "ActivityCount").Actual);
    }

    [Fact]
    public void A_metric_without_actuals_stays_unavailable_not_zero()
    {
        var root = Build([Tenant("ActivityCount", null, 20m)]);

        Assert.Null(Only(root, "ActivityCount").Actual);
    }

    [Fact]
    public void Users_without_a_team_go_under_the_Unteamed_node_after_the_teams()
    {
        var root = Build([User(Solo, "WonCount", null, 5m), Team(TeamA, "WonCount", null, 9m)]);

        Assert.Equal(["Team", "Unteamed"], root.Children.Select(c => c.Kind));
        var unteamed = root.Children[1];
        Assert.Null(unteamed.Id);
        Assert.Equal("Solo", Assert.Single(unteamed.Children).Name);
        Assert.Equal(5m, Only(unteamed, "WonCount").ChildTotal);
    }

    [Fact]
    public void A_team_target_whose_team_no_longer_exists_becomes_a_DeletedTeam_node_with_its_value_kept()
    {
        var gone = Guid.NewGuid();
        var root = Build([Tenant("WonCount", null, 30m), Team(gone, "WonCount", null, 20m), Team(TeamA, "WonCount", null, 5m)]);

        Assert.Equal(["Team", "DeletedTeam"], root.Children.Select(c => c.Kind));
        var deleted = root.Children[1];
        Assert.Equal((gone, null), (deleted.Id, deleted.Name));
        Assert.Equal(20m, Only(deleted, "WonCount").Target);
        Assert.Equal(25m, Only(root, "WonCount").ChildTotal);
    }

    [Fact]
    public void Slices_that_do_not_cover_the_period_report_a_problem_instead_of_a_partial_target()
    {
        var half = new TreeTarget("WonCount", "Tenant", null, null, null, Start, new DateOnly(2033, 1, 15), 10m);
        var root = Build([half]);

        var row = Only(root, "WonCount");
        Assert.Null(row.Target);
        Assert.NotNull(row.Problem);
    }

    [Fact]
    public void An_empty_tree_is_just_the_tenant_node()
    {
        var root = Build([]);

        Assert.Equal("Tenant", root.Kind);
        Assert.Empty(root.Metrics);
        Assert.Empty(root.Children);
    }
}
