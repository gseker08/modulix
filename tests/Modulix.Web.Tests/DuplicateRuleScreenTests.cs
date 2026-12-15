using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Mükerrer kuralları ekranının istemci mantığı: koşul özeti, alan/eşleşme kısıtları, durum rozeti, düzenleme görünürlüğü.</summary>
public class DuplicateRuleScreenTests
{
    private static DuplicateRuleConditionDto Condition(string field, string mode, int? length, int position) =>
        new(Guid.NewGuid(), 1, Guid.NewGuid(), field, mode, length, position);

    [Fact]
    public void Summary_KosullariSiraylaBirlestirir()
    {
        string summary = DuplicateRuleText.Summary(
        [
            Condition("city", "Exact", null, 2),
            Condition("name", "FirstN", 4, 1),
        ]);

        Assert.Equal(DuplicateRuleText.ConditionText("name", "FirstN", 4) + " + " + DuplicateRuleText.FieldLabel("city"), summary);
    }

    [Theory]
    [InlineData("company", "email", new[] { "Exact" })]
    [InlineData("contact", "phone", new[] { "Exact" })]
    [InlineData("company", "name", new[] { "Exact", "FirstN", "LastN", "Similar" })]
    [InlineData("company", "city", new[] { "Exact", "FirstN", "LastN" })]
    [InlineData("contact", "lastName", new[] { "Exact", "FirstN", "LastN", "Similar" })]
    [InlineData("lead", "email", new[] { "Exact", "FirstN", "LastN" })]
    [InlineData("lead", "companyName", new[] { "Exact", "FirstN", "LastN" })]
    public void ModesFor_AlanaGoreEslesmeTurleriniSinirlar(string type, string field, string[] expected) =>
        Assert.Equal(expected, DuplicateRuleText.ModesFor(type, field));

    [Fact]
    public void FieldsFor_SunucuKatalogununAynasidir()
    {
        Assert.Equal(["name", "taxNumber", "email", "phone", "city"], DuplicateRuleText.FieldsFor("company"));
        Assert.Equal(["firstName", "lastName", "email", "phone"], DuplicateRuleText.FieldsFor("contact"));
        Assert.Equal(["firstName", "lastName", "companyName", "email", "phone"], DuplicateRuleText.FieldsFor("lead"));
        Assert.Empty(DuplicateRuleText.FieldsFor("x"));
    }

    [Fact]
    public void AvailableFields_FirmadaIletisimAlaniBirdenFazlaSecilemez()
    {
        var available = DuplicateRuleText.AvailableFields("company", ["email"], "name");

        Assert.Contains("name", available);
        Assert.DoesNotContain("phone", available);
        Assert.DoesNotContain("email", available);
        Assert.Contains("phone", DuplicateRuleText.AvailableFields("lead", ["email"], "name"));
    }

    [Fact]
    public void CanAddCondition_UcteDurur()
    {
        Assert.True(DuplicateRuleText.CanAddCondition("company", ["name", "city"]));
        Assert.False(DuplicateRuleText.CanAddCondition("company", ["name", "city", "taxNumber"]));
    }

    [Fact]
    public void NormalizeMode_GecersizEslesmeTamEslesmeyeDoner()
    {
        Assert.Equal("Exact", DuplicateRuleText.NormalizeMode("company", "email", "FirstN"));
        Assert.Equal("Exact", DuplicateRuleText.NormalizeMode("company", "city", "Similar"));
        Assert.Equal("Similar", DuplicateRuleText.NormalizeMode("company", "name", "Similar"));
    }

    [Theory]
    [InlineData("company", "name", "Exact", null, null)]
    [InlineData("company", "name", "FirstN", 4, null)]
    [InlineData("company", "name", "FirstN", null, "dedup.error.length")]
    [InlineData("company", "name", "LastN", 51, "dedup.error.length")]
    [InlineData("company", "email", "FirstN", 3, "dedup.error.contactExact")]
    [InlineData("company", "city", "Similar", null, "dedup.error.similar")]
    [InlineData("contact", "city", "Exact", null, "dedup.error.field")]
    public void ValidateCondition_SunucuKurallariniUygular(string type, string field, string mode, int? length, string? expected) =>
        Assert.Equal(expected, DuplicateRuleText.ValidateCondition(type, field, mode, length));

    [Fact]
    public void ValidateSet_SayiTekrarVeIletisimSinirlari()
    {
        Assert.Equal("dedup.error.none", DuplicateRuleText.ValidateSet("company", []));
        Assert.Equal("dedup.error.max", DuplicateRuleText.ValidateSet("company", ["name", "city", "taxNumber", "phone"]));
        // Aynı alan iki koşulda olabilir (ör. ilk 4 ve son 4 karakter); sunucu da buna izin verir.
        Assert.Null(DuplicateRuleText.ValidateSet("company", ["name", "name"]));
        Assert.Equal("dedup.error.contactSingle", DuplicateRuleText.ValidateSet("contact", ["email", "phone"]));
        Assert.Null(DuplicateRuleText.ValidateSet("lead", ["email", "phone"]));
    }

    [Theory]
    [InlineData("Published", "stage-won")]
    [InlineData("Draft", "stage-open")]
    public void StatusBadge_DurumuTonaCevirir(string status, string expected) => Assert.Equal(expected, DuplicateRuleText.StatusBadge(status));

    [Fact]
    public void CanEdit_YayindakiKuralSalttOkunurdur()
    {
        Assert.True(DuplicateRuleText.CanEdit("Draft", true));
        Assert.False(DuplicateRuleText.CanEdit("Published", true));
        Assert.False(DuplicateRuleText.CanEdit("Draft", false));
    }
}
