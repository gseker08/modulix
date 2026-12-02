using Modulix.Core.Contracts.Localization;
using Modulix.Core.Localization;

namespace Modulix.Core.Tests.Localization;

/// <summary>
/// Sözlük metinlerinde çoğul biçimi (<c>{0:plural:tekil|çoğul}</c>): sayı 1 ise tekil, diğer her durumda çoğul. İstemci karşılığı
/// (<c>Modulix.Shared.Localization.PluralFormat</c>) <c>Modulix.Web.Tests/PluralFormatTests</c>'te aynı örneklerle sınanır.
/// </summary>
public class PluralFormatTests
{
    [Theory]
    [InlineData(0, "0 records")]
    [InlineData(1, "1 record")]
    [InlineData(2, "2 records")]
    [InlineData(1000, "1000 records")]
    public void The_word_follows_the_count(int count, string expected) =>
        Assert.Equal(expected, PluralFormat.Format("{0} {0:plural:record|records}", count));

    [Fact]
    public void Counts_of_other_types_and_numeric_strings_are_recognised_and_negative_or_fractional_are_plural()
    {
        Assert.Equal("1 record", PluralFormat.Format("{0} {0:plural:record|records}", 1L));
        Assert.Equal("1 record", PluralFormat.Format("{0} {0:plural:record|records}", "1"));
        Assert.Equal("1 record", PluralFormat.Format("{0} {0:plural:record|records}", 1m));
        Assert.Equal("-1 records", PluralFormat.Format("{0} {0:plural:record|records}", -1));
        Assert.Equal("1.5 records", PluralFormat.Format("{0} {0:plural:record|records}", 1.5));
    }

    [Fact]
    public void Several_placeholders_and_verbs_agree_independently()
    {
        const string text = "{0} {0:plural:request|requests} {0:plural:awaits|await} your decision, {1} {1:plural:day|days} left";

        Assert.Equal("1 request awaits your decision, 3 days left", PluralFormat.Format(text, 1, 3));
        Assert.Equal("4 requests await your decision, 1 day left", PluralFormat.Format(text, 4, 1));
    }

    [Fact]
    public void Plain_placeholders_keep_the_invariant_culture_and_other_format_specifiers_still_work()
    {
        Assert.Equal("1234.5 kayıt", PluralFormat.Format("{0} kayıt", 1234.5));
        Assert.Equal("1,234 / x", PluralFormat.Format("{0:N0} / {1}", 1234, "x"));
        Assert.Equal("a  b", PluralFormat.Format("a {0} b", (object?)null));
    }

    [Fact]
    public void A_form_without_two_parts_is_rejected()
    {
        Assert.Throws<FormatException>(() => PluralFormat.Format("{0:plural:record}", 1));
    }

    [Fact]
    public void The_english_dictionary_uses_the_singular_for_one_and_turkish_stays_plain()
    {
        var catalog = new TextCatalog();

        Assert.Equal("1 record", catalog.Get("en", "common.records", 1));
        Assert.Equal("7 records", catalog.Get("en", "common.records", 7));
        Assert.Equal("1 kayıt", catalog.Get("tr", "common.records", 1));
        Assert.Equal("1 record listed.", catalog.Get("en", "logistics.cargo-list.listed", 1));
        Assert.Equal("1 request awaits your decision", catalog.Get("en", "approvals.center.hero.waiting", 1));
    }

    [Fact]
    public void Server_messages_are_translated_with_the_plural_form()
    {
        var catalog = new TextCatalog();
        var message = ServerMessage.Of("server.record.too-many-filters", "En fazla {0} filtre verilebilir.", 1);

        Assert.Equal("At most 1 filter can be given.", catalog.Translate("en", message));
    }
}
