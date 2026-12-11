using Modulix.Core.Templates;

namespace Modulix.Core.Tests.Templates;

/// <summary>E-posta şablonu kuralları (ADR-0066): alan sözdizimi, dil seçimi sırası, ad normalleştirme.</summary>
public sealed class TemplateRulesTests
{
    [Theory]
    [InlineData("tr", true)]
    [InlineData("en", true)]
    [InlineData("az", true)]
    [InlineData("de", false)]
    [InlineData("TR", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_supported_languages_are_known(string? language, bool expected) =>
        Assert.Equal(expected, TemplateRules.IsKnownLanguage(language));

    [Fact]
    public void Placeholders_are_listed_once_in_first_seen_order()
    {
        IReadOnlyList<string> keys = TemplateRules.Placeholders("Sayın {{ alan.ad }}, {{gonderen.ad}} {{alan.ad}} {{alan.sehir}}");

        Assert.Equal(["alan.ad", "gonderen.ad", "alan.sehir"], keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("alan yok { {alan.ad} }")]
    public void Text_without_placeholders_gives_empty_list(string? text) =>
        Assert.Empty(TemplateRules.Placeholders(text));

    [Fact]
    public void Unknown_looking_placeholder_is_still_extracted_so_the_service_can_reject_it() =>
        Assert.Equal(["alan.yok"], TemplateRules.Placeholders("{{alan.yok}}"));

    [Fact]
    public void Name_key_ignores_case_and_extra_spaces() =>
        Assert.Equal(TemplateRules.NameKey("Teklif  Mektubu"), TemplateRules.NameKey("  teklif mektubu "));

    [Fact]
    public void Name_key_treats_dotless_i_and_upper_i_as_the_same_letter() =>
        Assert.Equal(TemplateRules.NameKey("AYNI ad"), TemplateRules.NameKey("Aynı ad"));

    [Fact]
    public void Requested_language_wins_when_filled() =>
        Assert.Equal("en", TemplateRules.ChooseLanguage("en", "az", ["tr", "en", "az"]));

    [Fact]
    public void Tenant_default_is_used_when_requested_is_missing_or_empty()
    {
        Assert.Equal("az", TemplateRules.ChooseLanguage(null, "az", ["tr", "az"]));
        Assert.Equal("az", TemplateRules.ChooseLanguage("en", "az", ["tr", "az"]));
    }

    [Fact]
    public void Turkish_is_used_before_other_languages()
    {
        Assert.Equal("tr", TemplateRules.ChooseLanguage(null, "en", ["az", "tr"]));
        Assert.Equal("tr", TemplateRules.ChooseLanguage("en", null, ["tr", "az"]));
    }

    [Fact]
    public void First_filled_language_is_the_last_resort()
    {
        Assert.Equal("en", TemplateRules.ChooseLanguage(null, null, ["az", "en"]));
        Assert.Null(TemplateRules.ChooseLanguage("tr", "tr", []));
    }

    [Fact]
    public void Body_limit_and_test_email_limit_are_positive_constants()
    {
        Assert.Equal(100_000, TemplateRules.BodyMaxLength);
        Assert.True(TemplateRules.TestEmailPerHour > 0);
    }
}
