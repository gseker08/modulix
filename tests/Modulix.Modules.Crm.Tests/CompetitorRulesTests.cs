using System.Globalization;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Rakip ad normalleştirme kuralı: boşluk ve harf büyüklüğü farkı sayılmaz.</summary>
public class CompetitorRulesTests
{
    [Theory]
    [InlineData("Acme", "ACME")]
    [InlineData("  acme  ", "ACME")]
    [InlineData("Acme   Yazilim  A.S.", "ACME YAZILIM A.S.")]
    [InlineData("acme yazilim", "ACME YAZILIM")]
    [InlineData("ACME YAZILIM", "ACME YAZILIM")]
    public void Normalize_trims_collapses_spaces_and_uppercases(string input, string expected) =>
        Assert.Equal(expected, CompetitorRules.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_returns_empty_for_blank_names(string? input) =>
        Assert.Equal(string.Empty, CompetitorRules.Normalize(input));

    [Fact]
    public void Normalize_treats_turkish_dotted_and_dotless_i_as_same()
    {
        string expected = CompetitorRules.Normalize("Işık Lojistik");
        Assert.Equal("IŞIK LOJISTIK", expected);
        Assert.Equal(expected, CompetitorRules.Normalize("IŞIK LOJİSTİK"));
        Assert.Equal(expected, CompetitorRules.Normalize("ışık lojistik"));
    }

    [Fact]
    public void Normalize_is_culture_invariant()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            Assert.Equal("IBM IZMIR", CompetitorRules.Normalize("ibm izmir"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Names_differing_only_in_case_or_spacing_normalize_equal() =>
        Assert.Equal(CompetitorRules.Normalize("Rakip  A"), CompetitorRules.Normalize(" rakip a "));
}
