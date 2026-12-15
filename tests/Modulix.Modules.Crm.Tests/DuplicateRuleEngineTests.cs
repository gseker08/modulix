using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Mükerrer kuralı motorunun saf karşılaştırma mantığı ve alan kataloğu doğrulaması.</summary>
public class DuplicateRuleEngineTests
{
    [Theory]
    [InlineData("Şişli Ticaret", "sisli ticaret")]
    [InlineData("  ACME,  A.Ş. ", "acme a s")]
    [InlineData("İstanbul", "istanbul")]
    public void Fold_lowers_strips_diacritics_and_punctuation(string input, string expected) =>
        Assert.Equal(expected, DuplicateText.Fold(input));

    [Fact]
    public void Normalize_depends_on_the_field_kind()
    {
        Assert.Equal("a@b.test", DuplicateText.Normalize("email", " A@B.Test "));
        Assert.Equal("5321234567", DuplicateText.Normalize("phone", "+90 (532) 123-45 67".Replace("+90 ", string.Empty)));
        Assert.Equal("1234567890", DuplicateText.Normalize("taxNumber", "123 456 78-90"));
    }

    [Fact]
    public void Legal_words_do_not_break_similar_company_names()
    {
        Assert.True(DuplicateRuleEngine.SimilarNames(DuplicateRuleEngine.NameKey("Acme A.Ş."), DuplicateRuleEngine.NameKey("ACME Anonim Şirketi")));
        Assert.True(DuplicateRuleEngine.SimilarNames("acme", "acme lojistik"));
        Assert.False(DuplicateRuleEngine.SimilarNames("acme", "acmeda"));
        Assert.False(DuplicateRuleEngine.SimilarNames("ab", "ab"));
    }

    [Theory]
    [InlineData("ahmet", "ahmet", true)]
    [InlineData("ahmet", "ahmed", true)]
    [InlineData("ahmet", "ahmett", true)]
    [InlineData("ahmet", "mehmet", false)]
    [InlineData("ali", "alp", false)]
    [InlineData("a", "a", false)]
    public void Close_accepts_equal_or_single_character_differences(string a, string b, bool expected) =>
        Assert.Equal(expected, DuplicateRuleEngine.Close(a, b));

    [Fact]
    public void Result_limit_is_ten()
    {
        Assert.Equal(10, DuplicateRuleEngine.ResultLimit);
        Assert.Equal(3, DuplicateRule.MaxConditions);
        Assert.Equal(5, DuplicateRule.MaxPublishedPerType);
    }

    [Theory]
    [InlineData(DuplicateRuleTypes.Company, "name", DuplicateRuleMode.Similar, null, true)]
    [InlineData(DuplicateRuleTypes.Company, "city", DuplicateRuleMode.Similar, null, false)]
    [InlineData(DuplicateRuleTypes.Contact, "lastName", DuplicateRuleMode.Similar, null, true)]
    [InlineData(DuplicateRuleTypes.Contact, "email", DuplicateRuleMode.Similar, null, false)]
    [InlineData(DuplicateRuleTypes.Company, "firstName", DuplicateRuleMode.Exact, null, false)]
    [InlineData(DuplicateRuleTypes.Company, "website", DuplicateRuleMode.Exact, null, false)]
    [InlineData(DuplicateRuleTypes.Company, "name", DuplicateRuleMode.FirstN, 0, false)]
    [InlineData(DuplicateRuleTypes.Company, "name", DuplicateRuleMode.FirstN, 51, false)]
    [InlineData(DuplicateRuleTypes.Company, "name", DuplicateRuleMode.LastN, null, false)]
    [InlineData(DuplicateRuleTypes.Company, "name", DuplicateRuleMode.LastN, 50, true)]
    [InlineData(DuplicateRuleTypes.Lead, "companyName", DuplicateRuleMode.Exact, null, true)]
    public void Catalog_validation_follows_the_type_rules(string type, string field, string mode, int? length, bool valid) =>
        Assert.Equal(valid, DuplicateFieldCatalog.Validate(type, field, mode, length) is null);
}
