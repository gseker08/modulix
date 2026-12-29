using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Teklifte indirim politikası seçim listesinin ekran kuralları.</summary>
public class QuotePolicySelectionTests
{
    private static QuoteDiscountPolicyOptionDto Option(string name, int priority, bool stackable = true) =>
        new(Guid.NewGuid(), name, 5m, null, null, priority, stackable);

    [Fact]
    public void Copies_missing_from_the_options_stay_in_the_list_and_keep_their_copied_value()
    {
        QuoteDiscountPolicyOptionDto current = Option("Güncel", 20);
        var expired = new QuoteDiscountPolicyDto(Guid.NewGuid(), "Süresi dolan", 3m, null, null, 10, true);
        var changed = new QuoteDiscountPolicyDto(current.Id, "Güncel", 2m, null, null, 20, true);

        var choices = QuotePolicySelection.Choices([expired, changed], [current]);

        Assert.Equal([expired.PolicyId, current.Id], choices.Select(c => c.Id));
        Assert.Equal(2m, choices[1].Percent);
    }

    [Fact]
    public void Group_policies_are_listed_before_general_ones_and_empty_sections_are_omitted()
    {
        var copy = new QuoteDiscountPolicyDto(Guid.NewGuid(), "Bayi", 3m, null, null, 20, true, "Bayi", true);

        var choices = QuotePolicySelection.Choices([copy], [Option("Genel", 10)]);
        var sections = QuotePolicySelection.Sections(choices);

        Assert.Equal(["Bayi", "Genel"], sections.Select(s => Assert.Single(s.Items).Name));
        Assert.Single(QuotePolicySelection.Sections([Option("Yalnız genel", 1)]));
    }

    [Fact]
    public void An_exclusive_policy_cannot_be_combined_with_others()
    {
        QuoteDiscountPolicyOptionDto first = Option("A", 10), second = Option("B", 20), alone = Option("C", 30, stackable: false);
        QuoteDiscountPolicyOptionDto[] choices = [first, second, alone];

        Assert.False(QuotePolicySelection.Blocked(alone, choices, new HashSet<Guid>()));
        Assert.False(QuotePolicySelection.Blocked(second, choices, new HashSet<Guid> { first.Id }));
        Assert.True(QuotePolicySelection.Blocked(alone, choices, new HashSet<Guid> { first.Id }));
        Assert.True(QuotePolicySelection.Blocked(first, choices, new HashSet<Guid> { alone.Id }));
        Assert.False(QuotePolicySelection.Blocked(alone, choices, new HashSet<Guid> { alone.Id }));
    }
}
