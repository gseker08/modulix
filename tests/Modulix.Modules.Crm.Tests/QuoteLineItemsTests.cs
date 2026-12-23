using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Lifecycle;
using Modulix.Modules.Crm.Pricing;
using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Tests;

/// <summary>Belge şablonunun teklif kalem değerleri (ADR-0066 dilim d4; veritabanı gerektirmez).</summary>
public class QuoteLineItemsTests
{
    private static readonly LocalizedTexts Texts = new("tr", new KeyCatalog());

    private static int position;

    private static QuoteLine Line(string name, decimal net, string? group = null, string role = "Standard", bool included = true) =>
        new()
        {
            Name = name, GroupName = group, Net = net, ListAmount = net, UnitPrice = net, Quantity = 1m, Role = role, Included = included,
            UnitCost = 777.77m, Position = ++position,
        };

    private static QuoteLine Charge(string name, string presentation, string? group = "Ardiye") =>
        new()
        {
            Name = name, GroupName = group, Net = 45m, UnitPrice = 45m, Quantity = 1m, Included = true, SourceRuleId = Guid.NewGuid(),
            SurchargePresentation = presentation, Description = "iç hesap ayrıntısı", Position = ++position,
        };

    private static RecordLineSet Build(params QuoteLine[] lines) =>
        CrmQuoteLineItems.Build(QuoteDocumentComposer.Compose(lines), "TRY", Texts);

    [Fact]
    public void Values_are_formatted_like_the_customer_pdf()
    {
        QuoteLine line = Line("Depolama", 1234.5m, group: "Ardiye");
        line.ProductCode = "D-1";
        line.Quantity = 2.5m;
        line.UnitName = "gün";
        line.DiscountKind = "Percent";
        line.DiscountValue = 10m;
        line.TaxRatePercent = 20m;
        line.RecurringPeriod = "Monthly";

        IReadOnlyDictionary<string, string> values = Assert.Single(Build(line).Lines);

        Assert.Equal(
            ["1", "Ardiye", "D-1", "Depolama", "2,5", "gün", "1.234,50 TRY", "%10", "%20", "1.234,50 TRY", "crm.quote-pdf.period.monthly"],
            new[] { "sira", "grup", "kod", "urun", "miktar", "birim", "birimFiyat", "indirim", "kdvOrani", "tutar", "periyot" }.Select(k => values[k]));

        line.DiscountKind = "Amount";
        line.DiscountValue = 1234.5m;
        Assert.Equal("1.234,50", Build(line).Lines[0]["indirim"]);
        line.DiscountKind = "None";
        Assert.Equal("—", Build(line).Lines[0]["indirim"]);
    }

    [Fact]
    public void Value_keys_match_the_declared_fields_and_hold_no_cost_or_calculation_detail()
    {
        RecordLineSet set = Build(Line("Kalem", 100m, group: "Ardiye"), Charge("Ek ücret", SurchargeRules.SeparateLine));
        CrmQuoteLineItems provider = new(null!);

        Assert.All(set.Lines, l => Assert.Equal(provider.Fields.Select(f => f.Name).Order(), l.Keys.Order()));
        Assert.DoesNotContain(set.Lines.SelectMany(l => l.Values), v => v.Contains("777", StringComparison.Ordinal) || v.Contains("ayrıntısı", StringComparison.Ordinal));
        Assert.All(provider.Fields, f => Assert.Equal("crm.quote-line-field." + f.Name, f.TextKey));
    }

    [Fact]
    public void Optional_and_alternative_lines_carry_their_role_and_excluded_ones_have_no_amount()
    {
        RecordLineSet set = Build(Line("Ops", 10m, role: "Optional", included: false), Line("Alt", 20m, role: "Alternative", included: false));

        Assert.Equal("Ops\n" + Texts.Get("crm.public-quote.role.optional"), set.Lines[0]["urun"]);
        Assert.Equal("Alt\n" + Texts.Get("crm.public-quote.role.alternative"), set.Lines[1]["urun"]);
        Assert.All(set.Lines, l => Assert.Equal("—", l["tutar"]));
        Assert.Null(set.Note);
    }

    [Fact]
    public void Surcharge_presentation_decides_the_rows_and_the_note()
    {
        QuoteLine manual = Line("Kalem", 100m, group: "Ardiye");

        RecordLineSet separate = Build(manual, Charge("Ek", SurchargeRules.SeparateLine));
        Assert.Equal(["Kalem", "Ek"], separate.Lines.Select(l => l["urun"]));
        Assert.Null(separate.Note);

        foreach (string hidden in new[] { SurchargeRules.IncludedInGroup, SurchargeRules.BreakdownOnly })
        {
            RecordLineSet set = Build(manual, Charge("Ek", hidden));
            Assert.Equal(["Kalem"], set.Lines.Select(l => l["urun"]));
            Assert.Equal(Texts.Get("crm.public-quote.unlisted-charges-note"), set.Note);
        }
    }

    // Metinler anahtarla döner; sözlük eşliği mimari testlerle denetlenir.
    private sealed class KeyCatalog : ITextCatalog
    {
        public IReadOnlyDictionary<string, string> Bundle(string language) => new Dictionary<string, string>();

        public string Get(string language, string key, params object?[] args) => key;
    }
}
