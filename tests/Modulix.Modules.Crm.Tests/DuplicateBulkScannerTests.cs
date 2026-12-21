using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Toplu mükerrer taramasının saf algoritması: gruplama, güç, boş değer, "mükerrer değil" ve sınırlar.</summary>
public class DuplicateBulkScannerTests
{
    private static readonly IReadOnlySet<(Guid Low, Guid High)> NoDismissals = new HashSet<(Guid, Guid)>();

    private static ScanRecord Lead(string? email, string? name = null) => new(
        Guid.NewGuid(),
        new Dictionary<string, string?> { ["email"] = email, ["lastName"] = name },
        new Dictionary<string, IReadOnlyCollection<string>>());

    private static ScanRule Exact(string field, bool ignoreEmpty = true, string name = "Kural") =>
        new(name, ignoreEmpty, [new ScanCondition(field, DuplicateRuleMode.Exact, null)]);

    [Fact]
    public void Records_with_the_same_exact_value_form_one_exact_group()
    {
        ScanRecord a = Lead("a@x.test");
        ScanRecord b = Lead(" A@X.test ");
        ScanRecord c = Lead("c@x.test");

        ScanOutput output = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], [a, b, c], NoDismissals);

        ScanGroupResult group = Assert.Single(output.Groups);
        Assert.Equal(DuplicateGroupStrength.Exact, group.Strength);
        Assert.Equal(new[] { a.Id, b.Id }.Order(), group.MemberIds.Order());
        Assert.False(output.IsPartial);
    }

    [Fact]
    public void Transitive_pairs_collapse_into_a_single_group()
    {
        ScanRecord a = Lead("a@x.test", "Yilmaz");
        ScanRecord b = Lead("a@x.test", "Kaya");
        ScanRecord c = Lead("c@x.test", "Kaya");
        ScanRule[] rules = [Exact("email", name: "E-posta"), Exact("lastName", name: "Soyad")];

        ScanOutput output = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, rules, [a, b, c], NoDismissals);

        ScanGroupResult group = Assert.Single(output.Groups);
        Assert.Equal(3, group.MemberIds.Count);
        Assert.Equal(2, group.RuleNames.Count);
    }

    [Fact]
    public void Empty_values_never_match_and_the_ignore_empty_flag_drops_the_condition()
    {
        ScanRecord a = Lead(null, "Kaya");
        ScanRecord b = Lead(null, "Kaya");
        Assert.Empty(DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], [a, b], NoDismissals).Groups);

        ScanRule combined = new("Birlesik", false,
            [new ScanCondition("lastName", DuplicateRuleMode.Exact, null), new ScanCondition("email", DuplicateRuleMode.Exact, null)]);
        Assert.Empty(DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [combined], [a, b], NoDismissals).Groups);
        ScanRule ignoring = combined with { IgnoreEmpty = true };
        Assert.Single(DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [ignoring], [a, b], NoDismissals).Groups);
    }

    [Fact]
    public void A_dismissed_pair_is_not_an_edge()
    {
        ScanRecord a = Lead("a@x.test");
        ScanRecord b = Lead("a@x.test");
        HashSet<(Guid, Guid)> dismissed = [DuplicateDismissal.Order(a.Id, b.Id)];

        Assert.Empty(DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], [a, b], dismissed).Groups);
    }

    [Fact]
    public void A_non_exact_rule_makes_the_group_possible()
    {
        ScanRecord a = Lead("a@x.test", "Yilmazoglu");
        ScanRecord b = Lead("b@x.test", "Yilmazer");
        ScanRule prefix = new("Ilk 5", true, [new ScanCondition("lastName", DuplicateRuleMode.FirstN, 5)]);

        ScanOutput output = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [prefix], [a, b], NoDismissals);

        Assert.Equal(DuplicateGroupStrength.Possible, Assert.Single(output.Groups).Strength);
    }

    [Fact]
    public void Limits_mark_the_result_partial_instead_of_failing()
    {
        List<ScanRecord> records = [.. Enumerable.Range(0, 5).Select(_ => Lead("same@x.test"))];

        ScanOutput members = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], records, NoDismissals, new ScanLimits(MaxMembersPerGroup: 3));
        Assert.Contains(ScanPartialReasons.GroupMembersLimit, members.PartialReasons);
        Assert.Equal(3, members.Groups[0].MemberIds.Count);

        ScanOutput block = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], records, NoDismissals, new ScanLimits(MaxBlockSize: 4));
        Assert.Contains(ScanPartialReasons.BlockTooLarge, block.PartialReasons);
        Assert.Empty(block.Groups);

        ScanOutput comparisons = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], records, NoDismissals, new ScanLimits(MaxComparisons: 2));
        Assert.Contains(ScanPartialReasons.ComparisonLimit, comparisons.PartialReasons);

        List<ScanRecord> pairs = [.. Enumerable.Range(0, 3).SelectMany(i => new[] { Lead($"{i}@x.test"), Lead($"{i}@x.test") })];
        ScanOutput groups = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], pairs, NoDismissals, new ScanLimits(MaxGroups: 2));
        Assert.Equal(2, groups.Groups.Count);
        Assert.Contains(ScanPartialReasons.GroupLimit, groups.PartialReasons);
    }

    [Fact]
    public void A_cancelled_token_marks_the_result_partial_with_the_time_limit()
    {
        List<ScanRecord> records = [Lead("a@x.test"), Lead("a@x.test")];
        using CancellationTokenSource cts = new();
        cts.Cancel();

        ScanOutput output = DuplicateBulkScanner.Scan(DuplicateRuleTypes.Lead, [Exact("email")], records, NoDismissals, null, cts.Token);

        Assert.Contains(ScanPartialReasons.TimeLimit, output.PartialReasons);
    }
}
