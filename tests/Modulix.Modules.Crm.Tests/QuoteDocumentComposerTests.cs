using Modulix.Core.Contracts.Localization;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Endpoints;
using Modulix.Modules.Crm.Pricing;
using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Tests;

/// <summary>
/// Müşteri belgesinde ek ücret gösterimi (ADR-0018 devamı, Dilim 2c): ayrı satır, gruba dahil (alt toplam) ve yalnız döküm (ayrıca gösterilmeyen ek ücret).
/// Gizlenen şey belge verisine hiç girmez; açıklama (hesabın iç ayrıntısı) hiçbir ek ücret satırında müşteriye verilmez (veritabanı gerektirmez).
/// </summary>
public class QuoteDocumentComposerTests
{
    private static int position;

    private static QuoteLine Manual(string name, string? group, decimal net, bool included = true, string? description = null) =>
        new() { Name = name, GroupName = group, Net = net, ListAmount = net, Included = included, Description = description, Position = ++position, Quantity = 1m, UnitPrice = net };

    private static QuoteLine Charge(string name, string? group, decimal net, string presentation) =>
        new()
        {
            Name = name, GroupName = group, Net = net, ListAmount = net, Included = true, SourceRuleId = Guid.NewGuid(), SurchargePresentation = presentation,
            Description = "%10 × 150 × 3 birim = 45 EUR (iç ayrıntı)", Position = ++position, Quantity = 1m, UnitPrice = net,
        };

    [Fact]
    public void Without_surcharges_the_lines_are_unchanged_and_nothing_is_flagged()
    {
        var lines = new[] { Manual("A", "Ardiye", 100m, description: "Not"), Manual("B", null, 50m) };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["A", "B"], result.Lines.Select(l => l.Name));
        Assert.Equal("Not", result.Lines[0].Description);
        Assert.Empty(result.GroupSubtotals);
        Assert.False(result.IncludesUnlistedCharges);
    }

    [Fact]
    public void A_separate_charge_follows_the_last_manual_line_of_its_group_and_never_shows_the_calculation_detail()
    {
        var lines = new[]
        {
            Manual("Ardiye 1", "Ardiye Bedeli", 100m), Manual("Gümrük", "Gümrük", 100m), Manual("Ardiye 2", "Ardiye Bedeli", 50m),
            Charge("ADR ek ücreti", "Ardiye Bedeli", 100m, SurchargeRules.SeparateLine),
            Charge("Grupsuz ücret", null, 10m, SurchargeRules.SeparateLine),
        };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["Ardiye 1", "Gümrük", "Ardiye 2", "ADR ek ücreti", "Grupsuz ücret"], result.Lines.Select(l => l.Name));
        Assert.Null(result.Lines.Single(l => l.Name == "ADR ek ücreti").Description);
        Assert.Empty(result.GroupSubtotals);
    }

    [Fact]
    public void An_included_in_group_charge_is_folded_into_the_group_subtotal_and_is_not_a_line()
    {
        var lines = new[]
        {
            Manual("Parsiyel ardiye", "Ardiye Bedeli", 150m), Manual("Pasif kalem", "Ardiye Bedeli", 999m, included: false), Manual("Beyanname", "Gümrük", 100m),
            Charge("ADR ek ücreti", "Ardiye Bedeli", 100m, SurchargeRules.IncludedInGroup),
            Charge("Demuraj", "ardiye bedeli", 45m, SurchargeRules.IncludedInGroup),
        };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["Parsiyel ardiye", "Pasif kalem", "Beyanname"], result.Lines.Select(l => l.Name));
        var subtotal = Assert.Single(result.GroupSubtotals);
        Assert.Equal(("Ardiye Bedeli", 295m), (subtotal.GroupName, subtotal.Net)); // 150 + 100 + 45; dahil olmayan kalem sayılmaz
        Assert.False(result.IncludesUnlistedCharges);
    }

    [Fact]
    public void An_included_in_group_charge_without_a_matching_group_is_shown_as_a_line_instead_of_being_hidden()
    {
        var lines = new[] { Manual("Kalem", "Ardiye", 100m), Charge("Başka grup ücreti", "Olmayan Grup", 20m, SurchargeRules.IncludedInGroup), Charge("Grupsuz", null, 5m, SurchargeRules.IncludedInGroup) };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["Kalem", "Başka grup ücreti", "Grupsuz"], result.Lines.Select(l => l.Name));
        Assert.Empty(result.GroupSubtotals);
    }

    [Fact]
    public void A_breakdown_only_charge_is_not_in_the_document_data_but_flags_the_unlisted_charges_note()
    {
        var lines = new[] { Manual("Kalem", "Ardiye", 100m), Charge("İç ek ücret", "Ardiye", 45m, SurchargeRules.BreakdownOnly) };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["Kalem"], result.Lines.Select(l => l.Name));
        Assert.DoesNotContain(result.Lines, l => l.Name == "İç ek ücret");
        Assert.True(result.IncludesUnlistedCharges);
        Assert.Empty(result.GroupSubtotals);
    }

    [Fact]
    public void All_three_modes_can_coexist_in_one_quote()
    {
        var lines = new[]
        {
            Manual("Parsiyel ardiye", "Ardiye Bedeli", 150m),
            Charge("Ayrı ücret", "Ardiye Bedeli", 10m, SurchargeRules.SeparateLine),
            Charge("Dahil ücret", "Ardiye Bedeli", 20m, SurchargeRules.IncludedInGroup),
            Charge("Dökümde ücret", "Ardiye Bedeli", 30m, SurchargeRules.BreakdownOnly),
        };

        var result = QuoteDocumentComposer.Compose(lines);

        Assert.Equal(["Parsiyel ardiye", "Ayrı ücret"], result.Lines.Select(l => l.Name));
        Assert.Equal(180m, Assert.Single(result.GroupSubtotals).Net); // 150 + 10 (görünen) + 20 (dahil); dökümde 30 alt toplamda da yok
        Assert.True(result.IncludesUnlistedCharges);
    }

    [Fact]
    public void Recurring_lines_get_their_own_totals_including_unlisted_charges()
    {
        var lines = new[]
        {
            Priced("Kurulum", null, 1000m, 100m, 20m), Priced("Yıllık bakım", "Yearly", 600m, 0m, 20m), Priced("Lisans", "Monthly", 200m, 20m, 10m),
            Priced("Destek", "Monthly", 100m, 0m, 20m), Priced("Seçilmeyen", "Quarterly", 50m, 0m, 20m, included: false),
            Charge("Dökümde ücret", null, 40m, SurchargeRules.BreakdownOnly),
        };

        var periods = QuoteDocumentComposer.Periods(lines)!;

        // Tek seferlik önce, sonra kısa dönemden uzuna; seçilmeyen kalemin dönemi yoktur.
        Assert.Equal([null, "Monthly", "Yearly"], periods.Select(p => p.Period));
        Assert.Equal((1040m, 100m, 940m), (periods[0].ListTotal, periods[0].DiscountTotal, periods[0].NetTotal)); // görünmeyen 40 dahil
        Assert.Equal((300m, 20m, 280m, 38m, 318m), (periods[1].ListTotal, periods[1].DiscountTotal, periods[1].NetTotal, periods[1].TaxTotal, periods[1].GrossTotal));
        Assert.Equal([(10m, 18m), (20m, 20m)], periods[1].TaxGroups.Select(t => (t.RatePercent, t.Tax)));
        Assert.All(periods, p => Assert.Equal(p.ListTotal - p.DiscountTotal, p.NetTotal));
    }

    [Fact]
    public void Period_totals_exist_only_when_a_recurring_line_is_included()
    {
        Assert.Null(QuoteDocumentComposer.Periods([Priced("Kurulum", null, 1000m, 0m, 20m), Priced("Seçilmeyen", "Monthly", 50m, 0m, 20m, included: false)]));
        // Yalnız dönemlik teklif: sıfır tutarlı tek seferlik blok yazılmaz.
        Assert.Equal("Monthly", Assert.Single(QuoteDocumentComposer.Periods([Priced("Lisans", "Monthly", 50m, 0m, 20m)])!).Period);
    }

    [Fact]
    public void Period_blocks_carry_their_own_policy_discount()
    {
        QuoteLine once = Priced("Kurulum", null, 1000m, 100m, 20m);
        once.PolicyDiscount = 100m;
        QuoteLine monthly = Priced("Lisans", "Monthly", 200m, 20m, 20m);
        monthly.PolicyDiscount = 20m;

        IReadOnlyList<QuoteSnapshotPeriod> periods = QuoteDocumentComposer.Periods([once, monthly])!;

        Assert.Equal([100m, 20m], periods.Select(p => p.PolicyDiscount));
    }

    [Fact]
    public void The_pdf_renders_with_separate_period_blocks()
    {
        var lines = new[] { Priced("Kurulum", null, 1000m, 100m, 20m), Priced("Lisans", "Monthly", 200m, 0m, 20m) };
        var snapshot = new QuoteDocumentSnapshot(
            1, "TK-2026-3", 1, "Teklif", null, new DateOnly(2026, 12, 28), null, DateTimeOffset.UtcNow, "TRY", false, "Anka Ltd.", null, null, null, null,
            new QuoteSellerInfo("Satıcı", null, null), QuoteDocumentComposer.Compose(lines).Lines, [new QuoteSnapshotTax(20m, 1100m, 220m)],
            1200m, 100m, 900m, 180m, 1080m, 0m, null, null, null, PeriodTotals: QuoteDocumentComposer.Periods(lines));

        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(QuotePdf.Render(snapshot, new LocalizedTexts("tr", new KeyCatalog())), 0, 5));
    }

    private static QuoteLine Priced(string name, string? period, decimal list, decimal discount, decimal rate, bool included = true)
    {
        decimal net = list - discount;
        decimal tax = net * rate / 100m;
        return new() { Name = name, RecurringPeriod = period, ListAmount = list, LineDiscount = discount, Net = net, Tax = tax, Gross = net + tax, TaxRatePercent = rate, Included = included, Position = ++position, Quantity = 1m, UnitPrice = list };
    }

    private sealed class KeyCatalog : ITextCatalog
    {
        public string Get(string language, string key, params object?[] args) => args.Length == 0 ? key : $"{key} {string.Join(' ', args)}";

        public IReadOnlyDictionary<string, string> Bundle(string language) => new Dictionary<string, string>();
    }

    [Fact]
    public void The_pdf_renders_with_subtotal_rows_and_the_unlisted_note_without_error()
    {
        var snapshot = new QuoteDocumentSnapshot(
            1, "TK-2026-1", 1, "Ardiye teklifi", null, new DateOnly(2026, 11, 25), null, DateTimeOffset.UtcNow, "EUR", false, "Anka Ltd.", null, null, null, null,
            new QuoteSellerInfo("Satıcı", null, null),
            [
                new QuoteSnapshotLine("Ardiye Bedeli", "ARD", "Parsiyel ardiye", null, 6m, null, 25m, "None", 0m, 20m, "Standard", false, true, null, 150m, 0m, 150m, 30m, 180m),
                new QuoteSnapshotLine("Ardiye Bedeli", null, "Ayrı ücret", null, 1m, null, 10m, "None", 0m, 20m, "Standard", false, true, null, 10m, 0m, 10m, 2m, 12m),
            ],
            [new QuoteSnapshotTax(20m, 180m, 36m)], 160m, 0m, 180m, 36m, 216m, 0m, null, null, null,
            [new QuoteSnapshotGroupSubtotal("Ardiye Bedeli", 180m)], IncludesUnlistedCharges: true,
            ReportingCurrency: "TRY", ExchangeRate: 40.25m, ExchangeRateDate: new DateOnly(2026, 11, 24), ReportingGross: 8694m);

        var pdf = QuotePdf.Render(snapshot, new LocalizedTexts("tr", new KeyCatalog()));

        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
        // Şablon sürümü 5: dönemlik tutarlar ayrı blokta (4: satır özellikleri eklendi, 3: gösterge tutarı satırı); daha önce sunulmuş belgeler eski haliyle kalır.
        Assert.Equal(5, QuotePdf.TemplateVersion);
    }

    [Fact]
    public void The_pdf_renders_without_a_reporting_amount()
    {
        var snapshot = new QuoteDocumentSnapshot(
            1, "TK-2026-2", 1, "Teklif", null, new DateOnly(2026, 11, 25), null, DateTimeOffset.UtcNow, "EUR", false, "Anka Ltd.", null, null, null, null,
            new QuoteSellerInfo("Satıcı", null, null),
            [new QuoteSnapshotLine(null, null, "Kalem", null, 1m, null, 100m, "None", 0m, 20m, "Standard", false, true, null, 100m, 0m, 100m, 20m, 120m)],
            [new QuoteSnapshotTax(20m, 100m, 20m)], 100m, 0m, 100m, 20m, 120m, 0m, null, null, null);

        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(QuotePdf.Render(snapshot, new LocalizedTexts("tr", new KeyCatalog())), 0, 5));
        Assert.Null(snapshot.ReportingGross);
    }

    [Fact]
    public void The_snapshot_line_carries_the_volume_discount_amount_only()
    {
        QuoteLine line = Manual("Kalem", null, 114m);
        line.VolumeDiscountListId = Guid.NewGuid();
        line.VolumeDiscountListName = "İç liste adı";
        line.VolumeDiscount = 6m;

        QuoteSnapshotLine snapshot = Assert.Single(QuoteDocumentComposer.Compose([line]).Lines);

        Assert.Equal(6m, snapshot.VolumeDiscount);
        // İndirim listesinin adı ve kimliği müşteri belgesine girmez.
        Assert.DoesNotContain("İç liste adı", System.Text.Json.JsonSerializer.Serialize(snapshot));
    }
}
