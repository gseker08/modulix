using Modulix.Modules.Logistics.Domain;
using Modulix.Modules.Logistics.Lifecycle;

namespace Modulix.Modules.Logistics.Tests;

/// <summary>
/// ADR-0038 (tekliften taşıma talebi): köprünün saf kuralları. İstek anahtarı biçimi, dış referansın sütun sınırına sığması ve yük tanımı
/// ön dolumunun yalnızca başlık ile kalem adlarından kurulup sınıra kırpılması.
/// </summary>
public class TransportRequestFromQuoteRulesTests
{
    [Theory]
    [InlineData("abcd1234", true)]
    [InlineData("ABCDEFGH12345678abcdefgh12345678", true)]
    [InlineData("abc1234", false)]
    [InlineData("ABCDEFGH12345678abcdefgh123456789", false)]
    [InlineData("abcd-1234", false)]
    [InlineData("abcd 1234", false)]
    [InlineData("abcd1234/", false)]
    [InlineData("abcd%1234", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Request_key_accepts_only_8_to_32_letters_and_digits(string? key, bool valid) =>
        Assert.Equal(valid, TransportRequestFromQuoteRules.IsValidRequestKey(key));

    [Fact]
    public void External_ref_joins_the_quote_id_and_the_key_and_fits_the_column()
    {
        Guid quoteId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        string longest = new('a', 32);

        Assert.Equal("0f8fad5bd9cb469fa16570867728950e/abcd1234", TransportRequestFromQuoteRules.ExternalRef(quoteId, "abcd1234"));
        Assert.True(TransportRequestFromQuoteRules.ExternalRef(quoteId, longest).Length <= TransportRequest.ExternalRefMaxLength);
    }

    [Fact]
    public void Cargo_description_uses_the_title_and_line_names_and_skips_blank_names()
    {
        Assert.Equal("Bakü taşıması: Tır navlunu, Gümrükleme", TransportRequestFromQuoteRules.CargoDescription(" Bakü taşıması ", ["Tır navlunu", " ", "Gümrükleme "]));
        Assert.Equal("Bakü taşıması", TransportRequestFromQuoteRules.CargoDescription("Bakü taşıması", []));
    }

    [Fact]
    public void Cargo_description_is_cut_at_the_field_limit()
    {
        string text = TransportRequestFromQuoteRules.CargoDescription("Başlık", Enumerable.Repeat(new string('x', 300), 20));

        Assert.Equal(CargoEntity.TextMaxLength, text.Length);
    }

    [Fact]
    public void Notes_carry_only_the_quote_number_and_revision()
    {
        Assert.Equal("Teklif T-2026-0042 V3", TransportRequestFromQuoteRules.Notes("T-2026-0042", 3));
    }

    [Fact]
    public void Quote_is_a_known_request_source()
    {
        Assert.Contains(TransportRequest.Sources.Quote, TransportRequest.Sources.All);
        Assert.True(TransportRequest.Sources.Quote.Length <= 20);
    }
}
