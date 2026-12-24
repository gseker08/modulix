using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Leads;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Müşteri adayı atama kurallarının saf çekirdeği (veritabanı gerektirmez).</summary>
public class LeadAssignmentRulesCoreTests
{
    private static readonly AssignmentFacts Web = new("web", "tekstil", "İstanbul", "TR", null, "High");
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static AssignmentRule Rule(
        string name, int position = 1, bool active = true, string? source = null, string? city = null, string? country = null,
        string? sector = null, string? priority = null, Guid? campaign = null,
        string distribution = LeadAssignmentDistribution.RoundRobin, int? max = null) =>
        new(Guid.CreateVersion7(), name, position, active, source, sector, city, country, campaign, priority, distribution, max);

    private static AssignmentMember Member(Guid user, int position) => new(user, position);

    [Fact]
    public void Empty_conditions_match_everything_and_all_conditions_are_anded()
    {
        Assert.True(LeadAssignmentRulesCore.Matches(Rule("hepsi"), Web));
        Assert.True(LeadAssignmentRulesCore.Matches(Rule("a", source: "web", country: "TR", priority: "High"), Web));
        Assert.False(LeadAssignmentRulesCore.Matches(Rule("b", source: "web", country: "DE"), Web));
        Assert.False(LeadAssignmentRulesCore.Matches(Rule("c", campaign: Guid.NewGuid()), Web));
        Assert.False(LeadAssignmentRulesCore.Matches(Rule("d", sector: "gida"), Web));
    }

    [Fact]
    public void City_and_country_are_case_insensitive()
    {
        Assert.True(LeadAssignmentRulesCore.Matches(Rule("a", city: "ankara", country: "tr"), new AssignmentFacts(null, null, "ANKARA", "TR", null, null)));
        Assert.False(LeadAssignmentRulesCore.Matches(Rule("b", city: "Ankara"), new AssignmentFacts(null, null, null, null, null, null)));
    }

    [Fact]
    public void Inactive_rules_are_ignored_and_first_by_position_wins()
    {
        var late = Rule("geç", position: 5);
        var early = Rule("erken", position: 1);
        var off = Rule("pasif", position: 0, active: false);

        var matching = LeadAssignmentRulesCore.Matching([late, off, early], Web);

        Assert.Equal(["erken", "geç"], matching.Select(r => r.Name));
    }

    [Fact]
    public void Team_members_are_merged_once_and_the_direct_position_wins()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();

        var pool = LeadAssignmentRulesCore.MergePool(
            [Member(a, 5)],
            [Member(a, 1), Member(b, 4), Member(b, 2), Member(c, 3)]);

        Assert.Equal(3, pool.Count);
        Assert.Equal(5, pool.Single(m => m.UserId == a).Position);
        Assert.Equal(2, pool.Single(m => m.UserId == b).Position);
        Assert.Equal(b, LeadAssignmentRulesCore.PickMember(Rule("rr"), pool, _ => null));
    }

    [Fact]
    public void Round_robin_cycles_and_never_assigned_member_goes_first()
    {
        var rule = Rule("rr");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var members = new[] { Member(a, 1), Member(b, 2), Member(c, 3) };
        var last = new Dictionary<Guid, DateTimeOffset?>();

        var order = new List<Guid>();
        for (int i = 0; i < 6; i++)
        {
            Guid pick = LeadAssignmentRulesCore.PickMember(rule, members, u => new AssignmentLoad(0, last.GetValueOrDefault(u)))!.Value;
            order.Add(pick);
            last[pick] = T0.AddMinutes(i);
        }

        Assert.Equal([a, b, c, a, b, c], order);
    }

    [Fact]
    public void Round_robin_survives_pool_changes()
    {
        var rule = Rule("rr");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), newcomer = Guid.NewGuid();
        var last = new Dictionary<Guid, DateTimeOffset?> { [a] = T0, [b] = T0.AddMinutes(1) };

        // Yeni gelen hiç atanmadığı için sıradaki odur; ayrılan üyenin geçmişi seçimi bozmaz.
        Assert.Equal(newcomer, LeadAssignmentRulesCore.PickMember(rule, [Member(a, 1), Member(b, 2), Member(newcomer, 3)], u => new AssignmentLoad(0, last.GetValueOrDefault(u))));
        Assert.Equal(b, LeadAssignmentRulesCore.PickMember(rule, [Member(b, 2)], u => new AssignmentLoad(0, last.GetValueOrDefault(u))));
        Assert.Null(LeadAssignmentRulesCore.PickMember(rule, [], _ => null));
    }

    [Fact]
    public void Round_robin_tie_breaks_by_member_position()
    {
        var rule = Rule("rr");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();

        Assert.Equal(b, LeadAssignmentRulesCore.PickMember(rule, [Member(a, 2), Member(b, 1)], _ => null));
    }

    [Fact]
    public void Least_loaded_picks_fewest_open_then_oldest_then_position()
    {
        var rule = Rule("ll", distribution: LeadAssignmentDistribution.LeastLoaded);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var members = new[] { Member(a, 1), Member(b, 2), Member(c, 3) };

        var loads = new Dictionary<Guid, AssignmentLoad> { [a] = new(3, T0), [b] = new(1, T0.AddMinutes(5)), [c] = new(1, T0.AddMinutes(2)) };
        Assert.Equal(c, LeadAssignmentRulesCore.PickMember(rule, members, u => loads[u]));

        loads[c] = new AssignmentLoad(1, T0.AddMinutes(5));
        Assert.Equal(b, LeadAssignmentRulesCore.PickMember(rule, members, u => loads[u]));
    }

    [Fact]
    public void Full_members_are_skipped_and_next_rule_is_tried()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var first = Rule("dolu", position: 1, max: 2);
        var second = Rule("yedek", position: 2);
        var pools = new Dictionary<Guid, IReadOnlyList<AssignmentMember>>
        {
            [first.Id] = [Member(a, 1)],
            [second.Id] = [Member(b, 1)],
        };

        var choice = LeadAssignmentRulesCore.Choose(
            [first, second], Web, id => pools[id], (_, user) => user == a ? new AssignmentLoad(2, T0) : null);

        Assert.Equal(new AssignmentChoice(second.Id, b), choice);
    }

    [Fact]
    public void No_match_or_empty_pool_gives_no_choice()
    {
        var rule = Rule("a", source: "fuar");
        Assert.Null(LeadAssignmentRulesCore.Choose([rule], Web, _ => [Member(Guid.NewGuid(), 1)], (_, _) => null));
        Assert.Null(LeadAssignmentRulesCore.Choose([Rule("b")], Web, _ => [], (_, _) => null));
        Assert.Null(LeadAssignmentRulesCore.Choose([Rule("c", active: false)], Web, _ => [Member(Guid.NewGuid(), 1)], (_, _) => null));
    }
}
