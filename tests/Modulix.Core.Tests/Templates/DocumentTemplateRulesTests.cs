using Modulix.Core.Templates;
using Modulix.Core.Templates.Documents;

namespace Modulix.Core.Tests.Templates;

public sealed class DocumentTemplateRulesTests
{
    [Fact]
    public void Scope_key_has_a_fixed_format()
    {
        Guid team = Guid.Parse("11111111-1111-1111-1111-111111111111");
        Guid owner = Guid.Parse("22222222-2222-2222-2222-222222222222");
        Assert.Equal("o", TemplateRules.ScopeKey(TemplateScope.Organization, null, owner));
        Assert.Equal("t:11111111111111111111111111111111", TemplateRules.ScopeKey(TemplateScope.Team, team, owner));
        Assert.Equal("p:22222222222222222222222222222222", TemplateRules.ScopeKey(TemplateScope.Personal, null, owner));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void Margin_is_limited(int margin, bool valid) => Assert.Equal(valid, DocumentTemplateRules.IsValidMargin(margin));

    [Fact]
    public void Unknown_fields_are_found_in_any_text()
    {
        HashSet<string> fields = ["subject"];
        HashSet<string> lineFields = ["urun"];
        Assert.Null(DocumentTemplateRules.FirstUnknownField(
            fields, lineFields, "{{alan.subject}} {{belge.tarih}} {{satir.urun}}", "{{ sirket.ad }}", "{{belge.hazirlayan}}"));
        Assert.Equal("gonderen.ad", DocumentTemplateRules.FirstUnknownField(fields, lineFields, "x", "y", "{{gonderen.ad}}"));
        Assert.Equal("satir.unitCost", DocumentTemplateRules.FirstUnknownField(fields, lineFields, "{{satir.unitCost}}"));
    }

    [Fact]
    public void Clean_removes_images_and_scripts()
    {
        Assert.Equal("<p>a</p>", DocumentTemplateRules.Clean("<p>a<img src=\"https://x.test/a.png\"><script>b</script></p>"));
    }

    [Fact]
    public void Copy_name_fits_the_limit()
    {
        Assert.Equal("Teklif (kopya)", DocumentTemplateRules.CopyName("Teklif", 1));
        Assert.Equal("Teklif (kopya 2)", DocumentTemplateRules.CopyName("Teklif", 2));
        Assert.Equal(DocumentTemplate.NameMaxLength, DocumentTemplateRules.CopyName(new string('a', 100), 3).Length);
    }
}
