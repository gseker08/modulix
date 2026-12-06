using System.Globalization;

using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>Güzergâh şehir normalleştirmesi (veritabanı gerektirmez).</summary>
public class LaneNormalizerTests
{
    [Theory]
    [InlineData("  İstanbul  ", "İstanbul")]
    [InlineData("Afyon   Karahisar", "Afyon Karahisar")]
    [InlineData("Afyon\t\nKarahisar", "Afyon Karahisar")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Normalize_trims_and_collapses_whitespace(string? input, string expected) =>
        Assert.Equal(expected, LaneNormalizer.Normalize(input));

    [Theory]
    [InlineData("ISPARTA", "ısparta")]
    [InlineData("İSTANBUL", "istanbul")]
    [InlineData("  Iğdır ", "ığdır")]
    [InlineData("Afyon  KARAHİSAR", "afyon karahisar")]
    public void Key_uses_turkish_lowercase(string input, string expected) =>
        Assert.Equal(expected, LaneNormalizer.Key(input));

    [Fact]
    public void Key_does_not_fold_accents()
    {
        Assert.NotEqual(LaneNormalizer.Key("Şanlıurfa"), LaneNormalizer.Key("Sanliurfa"));
        Assert.NotEqual(LaneNormalizer.Key("Isparta"), LaneNormalizer.Key("İsparta"));
    }

    [Fact]
    public void Key_is_culture_independent()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            string tr = LaneNormalizer.Key("ISPARTA İzmir");
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.Equal(tr, LaneNormalizer.Key("ISPARTA İzmir"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
