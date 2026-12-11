using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Birim grubu kuralları (katalog dilimi 1): katsayı hesabı, zincir (döngü, derinlik), anahtar üretimi. Veritabanı gerektirmez.</summary>
public class UnitGroupRulesTests
{
    private static readonly Guid Adet = Guid.NewGuid();
    private static readonly Guid Kutu = Guid.NewGuid();
    private static readonly Guid Koli = Guid.NewGuid();

    // adet (temel) <- kutu <- koli
    private static readonly Dictionary<Guid, Guid?> Chain = new() { [Adet] = null, [Kutu] = Adet, [Koli] = Kutu };

    [Fact]
    public void Factor_is_the_parent_factor_times_the_quantity()
    {
        Assert.Equal(12m, UnitGroupRules.ComputeFactor(1m, 12m));
        Assert.Equal(120m, UnitGroupRules.ComputeFactor(12m, 10m));
        Assert.Equal(0.0005m, UnitGroupRules.ComputeFactor(0.001m, 0.5m));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    [InlineData(-1, 5)]
    [InlineData(1_000_000_000, 1_001)] // 1e12'yi aşar
    public void An_out_of_range_factor_is_rejected(double parent, double quantity) =>
        Assert.Null(UnitGroupRules.ComputeFactor((decimal)parent, (decimal)quantity));

    [Fact]
    public void A_factor_with_more_than_ten_decimals_is_rejected() =>
        Assert.Null(UnitGroupRules.ComputeFactor(0.0000001m, 0.0000001m));

    [Fact]
    public void Overflow_is_rejected_instead_of_thrown() =>
        Assert.Null(UnitGroupRules.ComputeFactor(decimal.MaxValue, 2m));

    [Fact]
    public void Depth_counts_levels_from_the_base_unit()
    {
        Assert.Equal(1, UnitGroupRules.Depth(Adet, Chain));
        Assert.Equal(2, UnitGroupRules.Depth(Kutu, Chain));
        Assert.Equal(3, UnitGroupRules.Depth(Koli, Chain));
    }

    [Fact]
    public void A_unit_cannot_become_a_multiple_of_itself_or_of_its_descendant()
    {
        Assert.True(UnitGroupRules.WouldCycle(Adet, Adet, Chain));
        Assert.True(UnitGroupRules.WouldCycle(Kutu, Koli, Chain));
        Assert.False(UnitGroupRules.WouldCycle(Koli, Adet, Chain));
    }

    [Fact]
    public void Subtree_height_and_descendants_follow_the_chain()
    {
        Assert.Equal(2, UnitGroupRules.SubtreeHeight(Adet, Chain));
        Assert.Equal(0, UnitGroupRules.SubtreeHeight(Koli, Chain));
        Assert.Equal([Adet, Kutu, Koli], UnitGroupRules.Descendants(Adet, Chain));
        Assert.Equal([Koli], UnitGroupRules.Descendants(Koli, Chain));
    }

    [Theory]
    [InlineData("Adet", "adet")]
    [InlineData("Ağırlık Birimleri", "agirlik-birimleri")]
    [InlineData("  Çok   Özel / Şeyler!  ", "cok-ozel-seyler")]
    [InlineData("ÜÇ İŞ", "uc-is")]
    [InlineData("???", "group")]
    public void Slug_is_ascii_lowercase_with_dashes(string name, string expected) => Assert.Equal(expected, UnitGroupRules.Slug(name));

    [Fact]
    public void Slug_is_cut_to_the_key_length()
    {
        string slug = UnitGroupRules.Slug("Çok uzun bir birim grubu adı burada");
        Assert.True(slug.Length <= UnitGroupRules.KeyMaxLength);
        Assert.False(slug.EndsWith('-'));
    }

    [Fact]
    public void A_taken_key_gets_a_numeric_suffix_within_the_length_limit()
    {
        var taken = new HashSet<string> { "adet", "adet-2" };
        Assert.Equal("adet-3", UnitGroupRules.UniqueKey("adet", taken));
        Assert.Equal("yeni", UnitGroupRules.UniqueKey("yeni", taken));

        string longKey = new('a', UnitGroupRules.KeyMaxLength);
        string next = UnitGroupRules.UniqueKey(longKey, new HashSet<string> { longKey });
        Assert.Equal(UnitGroupRules.KeyMaxLength, next.Length);
        Assert.EndsWith("-2", next);
    }

    [Fact]
    public void The_six_legacy_keys_have_turkish_names()
    {
        Assert.Equal(CatalogRules.UnitGroups.Count, UnitGroupRules.LegacyGroupNames.Count);
        Assert.All(CatalogRules.UnitGroups, key => Assert.True(UnitGroupRules.LegacyGroupNames.ContainsKey(key)));
        Assert.Equal("Adet", UnitGroupRules.LegacyGroupNames["count"]);
    }
}
