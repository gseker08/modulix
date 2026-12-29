using System.Text.Json;
using Modulix.Shared.Reporting;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Rapor oluşturucunun koşul ağacı ile sunucu tanımı arasındaki dönüşüm ve rota tabanı.</summary>
public class ReportConditionNodeTests
{
    private static ReportFilterDto Leaf(string field, string op = "equals", string? value = "x") => new() { Field = field, Operator = op, Value = value };

    private static ReportFilterDto Group(string op, params ReportFilterDto[] items) => new() { Operator = op, Items = [.. items] };

    private static string Json(List<ReportFilterDto> filters) => JsonSerializer.Serialize(filters);

    private static void AssertRoundTrip(List<ReportFilterDto> filters) =>
        Assert.Equal(Json(filters), Json(ReportConditionNode.FromFilters(filters).ToFilters()));

    [Fact]
    public void Flat_list_stays_flat_and_keeps_every_condition()
    {
        List<ReportFilterDto> filters =
        [
            Leaf("status"), Leaf("status"), new ReportFilterDto { Field = "stage", Operator = "in", Values = ["a", "b"] }, Leaf("note", "isEmpty", null),
        ];

        ReportConditionNode root = ReportConditionNode.FromFilters(filters);

        Assert.Equal(ReportConditionNode.AllOf, root.Combinator);
        Assert.Equal(4, root.Leaves().Count());
        AssertRoundTrip(filters);
    }

    [Fact]
    public void Nested_groups_and_relative_dates_round_trip()
    {
        List<ReportFilterDto> filters =
        [
            Leaf("status"),
            Group("anyOf", Leaf("amount", "greater", "10"), Group("allOf", Leaf("createdAt", "relative", "lastDays:30"))),
        ];

        AssertRoundTrip(filters);
        Assert.Equal(3, ReportConditionNode.FromFilters(filters).ServerDepth);
    }

    [Fact]
    public void Single_any_group_opens_as_an_any_root_and_is_written_back_the_same()
    {
        List<ReportFilterDto> filters = [Group("anyOf", Leaf("a"), Leaf("b"))];

        ReportConditionNode root = ReportConditionNode.FromFilters(filters);

        Assert.Equal(ReportConditionNode.AnyOf, root.Combinator);
        Assert.Equal(2, root.Items.Count);
        Assert.Equal(2, root.ServerDepth);
        AssertRoundTrip(filters);
    }

    [Fact]
    public void Any_root_without_conditions_writes_no_group_and_any_root_counts_toward_depth()
    {
        ReportConditionNode root = ReportConditionNode.NewGroup(ReportConditionNode.AnyOf);
        Assert.Empty(root.ToFilters());

        ReportConditionNode outer = ReportConditionNode.NewGroup();
        ReportConditionNode inner = ReportConditionNode.NewGroup();
        inner.Items.Add(ReportConditionNode.NewLeaf());
        outer.Items.Add(inner);
        root.Items.Add(outer);

        Assert.True(root.ServerDepth > ReportConditionNode.MaxDepth);
    }

    [Theory]
    [InlineData("lastDays:1", true)]
    [InlineData("nextDays:365", true)]
    [InlineData("lastDays:0", false)]
    [InlineData("lastDays:366", false)]
    [InlineData("lastDays:", false)]
    public void Day_count_is_checked(string value, bool valid)
    {
        ReportConditionNode leaf = ReportConditionNode.NewLeaf();
        leaf.Value = value;

        Assert.True(leaf.NeedsDays);
        Assert.Equal(valid, leaf.HasValidDays);
    }

    [Fact]
    public void Switching_to_relative_and_back_resets_the_value()
    {
        ReportConditionNode leaf = ReportConditionNode.NewLeaf();
        leaf.Value = "2026-01-01";

        leaf.SetOperator(ReportConditionNode.Relative);
        Assert.Equal("thisMonth", leaf.Value);
        leaf.SetPeriod(ReportConditionNode.LastDays);
        Assert.Equal("lastDays:30", leaf.Value);
        leaf.SetDays("7");
        Assert.Equal("lastDays:7", leaf.Value);

        leaf.SetOperator("equals");
        Assert.Equal(string.Empty, leaf.Value);
    }

    [Theory]
    [InlineData("raporlar", ReportRoutes.Center)]
    [InlineData("raporlar/yeni?kopya=1", ReportRoutes.Center)]
    [InlineData("crm/raporlarim", ReportRoutes.CrmMine)]
    [InlineData("crm/raporlarim/yeni?hazir=a", ReportRoutes.CrmMine)]
    [InlineData("crm/raporlarimx", ReportRoutes.Center)]
    public void Route_base_follows_the_address(string path, string expected) => Assert.Equal(expected, ReportRoutes.BaseOf(path));
}
