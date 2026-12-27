using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Modül kartları ve bölümlü pencere: etkin bölüm seçimi ve kart sayıları.</summary>
public sealed class SectionSummaryTests
{
    private static readonly SectionSummary[] Sections = [new("crm", "CRM", 2, 5), new("hr", "İK", 0, 3)];

    [Fact]
    public void Istenen_bolum_listedeyse_etkin_kalir() => Assert.Equal("hr", SectionSummary.ActiveKey(Sections, "hr"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("fleet")]
    public void Listede_olmayan_bolum_yerine_ilk_bolum_acilir(string? wanted) =>
        Assert.Equal("crm", SectionSummary.ActiveKey(Sections, wanted));

    [Fact]
    public void Bos_listede_etkin_bolum_yoktur() => Assert.Null(SectionSummary.ActiveKey([], "crm"));

    [Fact]
    public void Erisim_kartlari_verilen_ve_toplam_izni_sayar()
    {
        AccessModule module = new("crm", "CRM",
        [
            new AccessRow("crm.companies.read", "Firmaları görüntüler", "crm", Granted: true, []),
            new AccessRow("crm.companies.write", "Firmaları düzenler", "crm", Granted: false, []),
        ]);

        SectionSummary card = Assert.Single(AccessOverview.Summaries([module]));
        Assert.Equal(new SectionSummary("crm", "CRM", 1, 2), card);
    }
}
