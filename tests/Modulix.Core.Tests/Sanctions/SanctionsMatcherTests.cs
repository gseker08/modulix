using Modulix.Core.Contracts.Sanctions;
using Modulix.Core.Sanctions;

namespace Modulix.Core.Tests.Sanctions;

public class SanctionsMatcherTests
{
    private static ParsedSanctionsEntry Entry(
        string name, string[]? aliases = null, SanctionsIdentifier[]? identifiers = null, SanctionsEntryKind kind = SanctionsEntryKind.Unknown) =>
        new("k1", kind, name, aliases ?? [], identifiers ?? [], null);

    private static IReadOnlyList<SanctionsCandidate> Match(ParsedSanctionsEntry entry, SanctionsScreeningQuery query) =>
        new SanctionsMatcher([new SanctionsIndexEntry(SanctionsSource.Un, entry)]).Match(query);

    [Theory]
    [InlineData("Işık Zorvan", "ISIK ZORVAN")]
    [InlineData("Çağrı Şahin", "Cagri Sahin")]
    [InlineData("İlkin Gözübüyük", "ilkin gozubuyuk")]
    [InlineData("Zorvan Kelmar Dastu", "Dastu Zorvan Kelmar")]
    [InlineData("Zorvan Kelmar A.Ş.", "Zorvan Kelmar Ltd. Şti.")]
    [InlineData("Zorvan Kelmar LLC", "Zorvan Kelmar GmbH")]
    [InlineData("Zorvan Kelmar L.L.C.", "Zorvan Kelmar A. Ş.")]
    [InlineData("Zorvan Kelmar Dış Ticaret", "Zorvan Kelmar Lojistik")]
    [InlineData("Vladimar Kostenu", "Vladimir Kostenu")]
    [InlineData("Ahmed Yusuf Karvani", "Ahmed Karvani")]
    [InlineData("Ali", "ALİ")]
    public void Ayni_ad_eslesir(string listed, string queried) =>
        Assert.Single(Match(Entry(listed), new SanctionsScreeningQuery(queried)));

    [Theory]
    [InlineData("Zorvan Ticaret A.Ş.", "Kelmar Ticaret A.Ş.")]
    [InlineData("Zorvan Lojistik", "Kelmar Lojistik")]
    [InlineData("Zorvan Shipping LLC", "Kelmar Shipping LLC")]
    [InlineData("Zorvan Kelmar", "Ticaret")]
    [InlineData("Global Shipping", "Global Lojistik")]
    [InlineData("Ali Zorvan", "Ali")]
    [InlineData("Ali", "Alı Veli")]
    [InlineData("Zorvan", "Zorvam")]
    [InlineData("Ahmet Karvani", "Mehmet Karvani")]
    [InlineData("Zorvan Kelmar Dastu Pirlan", "Zorvan Kelmar")]
    [InlineData("Zorvan Kelmar", "Nuri Demirtaş")]
    public void Ilgisiz_ya_da_yalniz_genel_sozcuk_ortakligi_eslesmez(string listed, string queried) =>
        Assert.Empty(Match(Entry(listed), new SanctionsScreeningQuery(queried)));

    [Fact]
    public void Takma_ad_uzerinden_eslesir()
    {
        SanctionsCandidate candidate = Assert.Single(
            Match(Entry("Zorvan Kelmar", ["Dastu Pirlan"]), new SanctionsScreeningQuery("Pirlan Dastu")));

        Assert.Equal(SanctionsMatchKind.Alias, candidate.MatchKind);
        Assert.Equal("Dastu Pirlan", candidate.MatchedName);
        Assert.Equal(1, candidate.Score);
    }

    [Fact]
    public void Vergi_no_ad_farkli_olsa_da_eslesir()
    {
        ParsedSanctionsEntry entry = Entry("Zorvan Kelmar", identifiers: [new(SanctionsIdentifierType.TaxNumber, "1234 567-890")]);

        SanctionsCandidate candidate = Assert.Single(Match(entry, new SanctionsScreeningQuery("Başka Ad", TaxNumber: "1234567890")));

        Assert.Equal(SanctionsMatchKind.TaxNumber, candidate.MatchKind);
    }

    [Fact]
    public void Kisa_kimlik_eslesmez()
    {
        ParsedSanctionsEntry entry = Entry("Zorvan Kelmar", identifiers: [new(SanctionsIdentifierType.TaxNumber, "1234567")]);

        Assert.Empty(Match(entry, new SanctionsScreeningQuery("Başka Ad", TaxNumber: "1234567")));
    }

    [Fact]
    public void Imo_ad_farkli_olsa_da_eslesir()
    {
        ParsedSanctionsEntry entry = Entry("Zorvan Star", identifiers: [new(SanctionsIdentifierType.Imo, "IMO 9999991")], kind: SanctionsEntryKind.Vessel);

        SanctionsCandidate candidate = Assert.Single(
            Match(entry, new SanctionsScreeningQuery("Yeni Gemi Adı", SanctionsEntryKind.Vessel, Imo: "9999991")));

        Assert.Equal(SanctionsMatchKind.Imo, candidate.MatchKind);
        Assert.Empty(Match(entry, new SanctionsScreeningQuery("Yeni Gemi Adı", Imo: "999999")));
    }

    [Fact]
    public void Gemi_taramasi_kisi_kaydini_getirmez() =>
        Assert.Empty(Match(Entry("Zorvan Kelmar", kind: SanctionsEntryKind.Person), new SanctionsScreeningQuery("Zorvan Kelmar", SanctionsEntryKind.Vessel)));

    [Fact]
    public void Parmak_izi_yalniz_esas_alan_degisince_degisir()
    {
        ParsedSanctionsEntry entry = Entry("Zorvan Kelmar", ["Dastu Pirlan", "Kelmar Z"]);

        Assert.Equal(
            SanctionsFingerprints.ForEntry(entry),
            SanctionsFingerprints.ForEntry(entry with { Aliases = ["Kelmar Z", "DASTU PIRLAN"], Program = "yeni" }));
        Assert.NotEqual(SanctionsFingerprints.ForEntry(entry), SanctionsFingerprints.ForEntry(entry with { Aliases = [] }));
        Assert.NotEqual(SanctionsFingerprints.ForSubject("Zorvan", null), SanctionsFingerprints.ForSubject("Zorvan", "1234567890"));
    }
}
