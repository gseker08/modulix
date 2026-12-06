using System.Xml.Linq;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.EDocuments;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>
/// Dilim 7 (e-Fatura/e-Arşiv) saf kuralları: belge numarası, durum geçişleri, gönderim öncesi denetim, şirket sayacı, UBL-TR üretimi ve
/// simülasyon sağlayıcısının belirlenimci davranışı. Veritabanı ve ağ gerekmez.
/// </summary>
public class EDocumentRulesTests
{
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";

    [Fact]
    public void Number_is_sixteen_characters_and_rejects_bad_prefix_or_range()
    {
        Assert.Equal("MFA2026000000001", EDocumentRules.FormatNumber("MFA", 2026, 1));
        Assert.Equal("A1B2027999999999", EDocumentRules.FormatNumber("A1B", 2027, 999_999_999));
        Assert.Throws<ArgumentException>(() => EDocumentRules.FormatNumber("mfa", 2026, 1));
        Assert.Throws<ArgumentException>(() => EDocumentRules.FormatNumber("MFAX", 2026, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EDocumentRules.FormatNumber("MFA", 2026, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EDocumentRules.FormatNumber("MFA", 2026, 1_000_000_000));
        Assert.False(EDocumentRules.IsValidPrefix("ÇŞĞ"));
        Assert.False(EDocumentRules.IsValidPrefix(null));
    }

    [Fact]
    public void Company_counter_is_separate_per_kind_and_restarts_each_year()
    {
        EDocumentProfile profile = new() { InvoicePrefix = "MFA", ArchivePrefix = "MAR" };
        Assert.Equal("MFA2026000000001", profile.TakeNumber(EDocument.Kinds.EInvoice, 2026));
        Assert.Equal("MFA2026000000002", profile.TakeNumber(EDocument.Kinds.EInvoice, 2026));
        Assert.Equal("MAR2026000000001", profile.TakeNumber(EDocument.Kinds.EArchive, 2026));
        Assert.Equal("MFA2027000000001", profile.TakeNumber(EDocument.Kinds.EInvoice, 2027));
        Assert.Equal("MAR2026000000002", profile.TakeNumber(EDocument.Kinds.EArchive, 2026));

        // Sayaç geri alınmaz: önceki yılın numarası sayaçtan verilmez (depo o yılın son numarasından bulur).
        Assert.Throws<InvalidOperationException>(() => profile.TakeNumber(EDocument.Kinds.EInvoice, 2026));
        Assert.Equal("MFA2027000000002", profile.TakeNumber(EDocument.Kinds.EInvoice, 2027));
    }

    [Theory]
    [InlineData("queued", "sending", true)]
    [InlineData("queued", "cancelled", true)]
    [InlineData("queued", "accepted", false)]
    [InlineData("sending", "queued", true)]
    [InlineData("sending", "cancelled", false)]
    [InlineData("sent", "delivered", true)]
    [InlineData("accepted", "cancelled", true)]
    [InlineData("accepted", "rejected", false)]
    [InlineData("failed", "sending", true)]
    [InlineData("rejected", "sending", false)]
    [InlineData("cancelled", "queued", false)]
    [InlineData("unknown", "queued", false)]
    public void Status_moves_follow_the_table(string from, string to, bool allowed) => Assert.Equal(allowed, EDocumentRules.CanMove(from, to));

    [Fact]
    public void Rejected_and_cancelled_documents_do_not_block_a_new_one()
    {
        Assert.False(EDocumentRules.IsActive(EDocument.Statuses.Rejected));
        Assert.False(EDocumentRules.IsActive(EDocument.Statuses.Cancelled));
        Assert.All(
            new[] { EDocument.Statuses.Queued, EDocument.Statuses.Sending, EDocument.Statuses.Sent, EDocument.Statuses.Delivered, EDocument.Statuses.Accepted, EDocument.Statuses.Failed },
            status => Assert.True(EDocumentRules.IsActive(status)));
    }

    [Fact]
    public void Kind_and_profile_follow_the_seller_and_the_recipient()
    {
        Assert.Equal(EDocument.Kinds.EInvoice, EDocumentRules.KindFor(sellerEInvoiceEnabled: true, receiverIsEInvoiceUser: true));
        Assert.Equal(EDocument.Kinds.EArchive, EDocumentRules.KindFor(sellerEInvoiceEnabled: true, receiverIsEInvoiceUser: false));
        Assert.Equal(EDocument.Kinds.EArchive, EDocumentRules.KindFor(sellerEInvoiceEnabled: false, receiverIsEInvoiceUser: true));
        Assert.Equal("TEMELFATURA", EDocumentRules.ProfileId(EDocument.Kinds.EInvoice, EDocument.Scenarios.Basic));
        Assert.Equal("TICARIFATURA", EDocumentRules.ProfileId(EDocument.Kinds.EInvoice, EDocument.Scenarios.Commercial));
        Assert.Equal("EARSIVFATURA", EDocumentRules.ProfileId(EDocument.Kinds.EArchive, null));
        Assert.True(EDocumentRules.IsTaxNumber("1234567890"));
        Assert.True(EDocumentRules.IsTaxNumber("12345678901"));
        Assert.False(EDocumentRules.IsTaxNumber("123456789"));
        Assert.False(EDocumentRules.IsTaxNumber("12345 7890"));
        Assert.False(EDocumentRules.IsTaxNumber("１２３４５６７８９０"));
    }

    [Fact]
    public void Check_reports_every_problem_of_the_invoice()
    {
        Assert.Empty(EDocumentRules.Check(new EDocumentCandidate("sales", "issued", "Alıcı", "1234567890", "TRY", null, [20m, 10m])));
        IReadOnlyList<EDocumentIssue> issues = EDocumentRules.Check(new EDocumentCandidate("sales", "issued", " ", "12", "EUR", null, [20m, 0m]));
        Assert.Equal(
            [EDocumentRules.IssueCodes.ExchangeRateMissing, EDocumentRules.IssueCodes.ReceiverNameMissing, EDocumentRules.IssueCodes.ReceiverTaxNumberInvalid, EDocumentRules.IssueCodes.ZeroTaxLine],
            issues.Select(i => i.Code).Order(StringComparer.Ordinal));
        Assert.Equal(2, issues.Single(i => i.Code == EDocumentRules.IssueCodes.ZeroTaxLine).Line);
        Assert.Contains(EDocumentRules.Check(new EDocumentCandidate("purchase", "issued", "A", "1234567890", "TRY", null, [20m])), i => i.Code == EDocumentRules.IssueCodes.NotSalesInvoice);
        Assert.Contains(EDocumentRules.Check(new EDocumentCandidate("sales", "draft", "A", "1234567890", "TRY", null, [20m])), i => i.Code == EDocumentRules.IssueCodes.NotIssued);
    }

    [Fact]
    public void Ubl_carries_the_frozen_totals_and_escapes_user_text()
    {
        Guid ettn = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");
        UblInvoice invoice = new(
            "TICARIFATURA", "MFA2026000000001", ettn, new DateOnly(2026, 12, 6), new TimeOnly(9, 5, 7), "EUR", 41.2345m, new DateOnly(2026, 12, 5),
            new UblParty("Satıcı <A.Ş.>", "9876543210", "Kadıköy", "Cad. & Sok.", "Kadıköy", "İstanbul", "urn:mail:gb@satici.com"),
            new UblParty("Ahmet \"Usta\" Yılmaz", "12345678901", null, null, null, "Ankara"),
            [
                new UblLine(1, "Ürün </cbc:Name>", "Açıklama", 2m, "kg", 100m, 10m, 20m, 180m, 36m, 216m),
                new UblLine(2, "Hizmet", null, 1m, null, 50m, 0m, 10m, 50m, 5m, 55m),
            ],
            230m, 41m, 271m, ["Not & açıklama"]);

        string xml = UblTrInvoiceBuilder.Build(invoice);
        XElement root = XDocument.Parse(xml).Root!;

        Assert.Equal("Invoice", root.Name.LocalName);
        Assert.Equal("TR1.2", root.Element(Cbc + "CustomizationID")!.Value);
        Assert.Equal("TICARIFATURA", root.Element(Cbc + "ProfileID")!.Value);
        Assert.Equal("MFA2026000000001", root.Element(Cbc + "ID")!.Value);
        Assert.Equal(ettn.ToString("D"), root.Element(Cbc + "UUID")!.Value);
        Assert.Equal("2026-12-06", root.Element(Cbc + "IssueDate")!.Value);
        Assert.Equal("SATIS", root.Element(Cbc + "InvoiceTypeCode")!.Value);
        Assert.Equal("EUR", root.Element(Cbc + "DocumentCurrencyCode")!.Value);
        Assert.Equal("2", root.Element(Cbc + "LineCountNumeric")!.Value);
        Assert.Equal("41.2345", root.Descendants(Cbc + "CalculationRate").Single().Value);

        XElement totals = root.Element(Cac + "LegalMonetaryTotal")!;
        Assert.Equal("230.00", totals.Element(Cbc + "TaxExclusiveAmount")!.Value);
        Assert.Equal("271.00", totals.Element(Cbc + "PayableAmount")!.Value);
        Assert.Equal("EUR", totals.Element(Cbc + "PayableAmount")!.Attribute("currencyID")!.Value);
        Assert.Equal("41.00", root.Element(Cac + "TaxTotal")!.Element(Cbc + "TaxAmount")!.Value);
        Assert.Equal(["10", "20"], root.Element(Cac + "TaxTotal")!.Elements(Cac + "TaxSubtotal").Select(s => s.Element(Cbc + "Percent")!.Value).Order(StringComparer.Ordinal));

        List<XElement> lines = [.. root.Elements(Cac + "InvoiceLine")];
        Assert.Equal(2, lines.Count);
        Assert.Equal("180.00", lines[0].Element(Cbc + "LineExtensionAmount")!.Value);
        Assert.Equal("KGM", lines[0].Element(Cbc + "InvoicedQuantity")!.Attribute("unitCode")!.Value);
        Assert.Equal("C62", lines[1].Element(Cbc + "InvoicedQuantity")!.Attribute("unitCode")!.Value);
        Assert.Equal(20m, UblTrInvoiceBuilder.DiscountOf(invoice.Lines[0]));
        Assert.Equal("Ürün </cbc:Name>", lines[0].Element(Cac + "Item")!.Element(Cbc + "Name")!.Value);

        // Kimlik şeması: 10 hane VKN, 11 hane TCKN; kişi alıcının adı ve soyadı ayrılır.
        Assert.Contains(root.Descendants(Cbc + "ID"), e => e.Attribute("schemeID")?.Value == "VKN" && e.Value == "9876543210");
        Assert.Contains(root.Descendants(Cbc + "ID"), e => e.Attribute("schemeID")?.Value == "TCKN" && e.Value == "12345678901");
        Assert.Contains("Satıcı &lt;A.Ş.&gt;", xml, StringComparison.Ordinal);
        Assert.Contains("Cad. &amp; Sok.", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("<cbc:Name>Ürün </cbc:Name>", xml, StringComparison.Ordinal);

        Assert.Equal(64, UblTrInvoiceBuilder.Sha256(xml).Length);
        Assert.Equal(UblTrInvoiceBuilder.Sha256(xml), UblTrInvoiceBuilder.Sha256(UblTrInvoiceBuilder.Build(invoice)));
    }

    [Fact]
    public void Ubl_drops_characters_that_are_invalid_in_xml()
    {
        Assert.Equal("Ürün adı\tdevam 😀", UblTrInvoiceBuilder.Clean("Ürün\u0000 adı\u0001\tdevam\uFFFF 😀\uD83D"));
        UblInvoice invoice = new(
            "EARSIVFATURA", "MAR2026000000001", Guid.NewGuid(), new DateOnly(2026, 12, 6), new TimeOnly(9, 0), "TRY", null, null,
            new UblParty("Satıcı", "9876543210", null, "Adres", "İlçe", "İl"), new UblParty("Alıcı\u0002 A.Ş.", "12345678901", null, null, null, null),
            [new UblLine(1, "Kalem\u000B", null, 1m, null, 10m, 0m, 20m, 10m, 2m, 12m)], 10m, 2m, 12m, []);
        string xml = UblTrInvoiceBuilder.Build(invoice);
        Assert.Contains("Alıcı A.Ş.", xml, StringComparison.Ordinal);
        Assert.Contains(">Kalem<", xml, StringComparison.Ordinal);
        XDocument.Parse(xml);
    }

    [Fact]
    public async Task Simulation_provider_is_deterministic_and_never_loses_a_received_document()
    {
        SimulationEDocumentProvider provider = new();
        Assert.True(provider.IsSimulation);
        Assert.True((await provider.LookupTaxpayerAsync("1234567890", CancellationToken.None)).IsEInvoiceUser);
        Assert.False((await provider.LookupTaxpayerAsync("1234567891", CancellationToken.None)).IsEInvoiceUser);
        Assert.False((await provider.LookupTaxpayerAsync("12345678902", CancellationToken.None)).IsEInvoiceUser);

        // Olağan akış: alındı → GİB'e ulaştı → kabul; aynı ETTN ikinci kez gönderilirse yeni belge oluşmaz.
        EDocumentSendRequest ok = Request("12345678901");
        Assert.Equal(EDocumentProviderState.NotFound, (await provider.GetStatusAsync(ok.Ettn, ok.Kind, CancellationToken.None)).State);
        EDocumentSendResult first = await provider.SendAsync(ok, CancellationToken.None);
        Assert.True(first.Accepted);
        Assert.Equal(first.ProviderReference, (await provider.SendAsync(ok, CancellationToken.None)).ProviderReference);
        Assert.Equal(EDocumentProviderState.Delivered, (await provider.GetStatusAsync(ok.Ettn, ok.Kind, CancellationToken.None)).State);
        Assert.Equal(EDocumentProviderState.Accepted, (await provider.GetStatusAsync(ok.Ettn, ok.Kind, CancellationToken.None)).State);
        Assert.Equal(EDocumentProviderState.Accepted, (await provider.GetStatusAsync(ok.Ettn, ok.Kind, CancellationToken.None)).State);

        // 99: kesin ret, belge sağlayıcıda yok. 98: yanıt yok ama belge alındı. 97: yanıt yok, belge de yok. 96: GİB reddi.
        EDocumentSendRequest refused = Request("12345678999");
        Assert.False((await provider.SendAsync(refused, CancellationToken.None)).Accepted);
        Assert.Equal(EDocumentProviderState.NotFound, (await provider.GetStatusAsync(refused.Ettn, refused.Kind, CancellationToken.None)).State);

        EDocumentSendRequest lost = Request("1234567898");
        await Assert.ThrowsAnyAsync<Exception>(() => provider.SendAsync(lost, CancellationToken.None));
        Assert.NotEqual(EDocumentProviderState.NotFound, (await provider.GetStatusAsync(lost.Ettn, lost.Kind, CancellationToken.None)).State);

        EDocumentSendRequest dropped = Request("1234567897");
        await Assert.ThrowsAnyAsync<Exception>(() => provider.SendAsync(dropped, CancellationToken.None));
        Assert.Equal(EDocumentProviderState.NotFound, (await provider.GetStatusAsync(dropped.Ettn, dropped.Kind, CancellationToken.None)).State);

        EDocumentSendRequest rejected = Request("1234567896");
        Assert.True((await provider.SendAsync(rejected, CancellationToken.None)).Accepted);
        await provider.GetStatusAsync(rejected.Ettn, rejected.Kind, CancellationToken.None);
        EDocumentStatusResult final = await provider.GetStatusAsync(rejected.Ettn, rejected.Kind, CancellationToken.None);
        Assert.Equal(EDocumentProviderState.Rejected, final.State);
        Assert.False(string.IsNullOrWhiteSpace(final.Message));
    }

    private static EDocumentSendRequest Request(string receiver) => new(
        Guid.NewGuid(), "MAR2026000000001", EDocument.Kinds.EArchive, "EARSIVFATURA", "<Invoice />", "9876543210", null, receiver, null);
}
