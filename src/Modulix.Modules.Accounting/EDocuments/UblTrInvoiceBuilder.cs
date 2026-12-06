using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>UBL belgesindeki taraf (satıcı ya da alıcı).</summary>
public sealed record UblParty(string Name, string TaxNumber, string? TaxOffice, string? Address, string? District, string? City, string? Alias = null);

/// <summary>UBL belgesindeki kalem; tutarlar faturadaki hesaplanmış değerlerdir.</summary>
public sealed record UblLine(
    int Position, string Name, string? Description, decimal Quantity, string? UnitName, decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent,
    decimal Net, decimal Tax, decimal Gross);

/// <summary>UBL-TR belgesinin girdisi: faturanın kesimde dondurulan verisi ve e-belge kimlikleri.</summary>
public sealed record UblInvoice(
    string ProfileId, string Number, Guid Ettn, DateOnly IssueDate, TimeOnly IssueTime, string Currency, decimal? ExchangeRate, DateOnly? ExchangeRateDate,
    UblParty Seller, UblParty Buyer, IReadOnlyList<UblLine> Lines, decimal NetTotal, decimal TaxTotal, decimal GrossTotal, IReadOnlyList<string> Notes);

/// <summary>
/// UBL-TR 1.2 (UBL 2.1 Invoice) üretici: saf işlevdir, ağ ve veritabanı kullanmaz. Belge imzasızdır; mali mühür/e-imza ve GİB'e iletim
/// sağlayıcının (özel entegratör) işidir. Tutarlar yeniden hesaplanmaz: fatura kesiminde dondurulan kalem ve toplam değerleri yazılır.
/// Metinler <see cref="XElement"/> ile yazıldığından kullanıcı girdisi XML'e kaçışlı girer. Dilim 1 yalnız satış faturası (SATIS) ve KDV
/// (vergi kodu 0015) üretir; tevkifat, istisna ve diğer vergiler sonraki dilimdedir.
/// </summary>
public static class UblTrInvoiceBuilder
{
    private const string VatCode = "0015";
    private const string DefaultUnitCode = "C62";

    private static readonly XNamespace Ns = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    // Birim adından UN/ECE Rec 20 koduna; bilinmeyen birim "adet" (C62) sayılır.
    private static readonly Dictionary<string, string> UnitCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adet"] = "C62", ["ad"] = "C62", ["kg"] = "KGM", ["kilogram"] = "KGM", ["g"] = "GRM", ["gram"] = "GRM", ["ton"] = "TNE",
        ["lt"] = "LTR", ["l"] = "LTR", ["litre"] = "LTR", ["m"] = "MTR", ["metre"] = "MTR", ["m2"] = "MTK", ["m²"] = "MTK", ["m3"] = "MTQ", ["m³"] = "MTQ",
        ["saat"] = "HUR", ["gün"] = "DAY", ["hafta"] = "WEE", ["ay"] = "MON", ["yıl"] = "ANN", ["paket"] = "PA", ["kutu"] = "BX", ["koli"] = "BX",
        ["km"] = "KMT", ["set"] = "SET", ["çift"] = "PR",
    };

    public static string UnitCode(string? unitName) =>
        !string.IsNullOrWhiteSpace(unitName) && UnitCodes.TryGetValue(unitName.Trim().TrimEnd('.'), out string? code) ? code : DefaultUnitCode;

    /// <summary>Belgeyi UTF-8 bildirimi olan, girintisiz XML metni olarak üretir.</summary>
    public static string Build(UblInvoice invoice)
    {
        string currency = invoice.Currency;
        decimal discountTotal = invoice.Lines.Sum(DiscountOf);

        XElement root = new(Ns + "Invoice",
            new XAttribute("xmlns", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cac", Cac.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc.NamespaceName),
            new XElement(Cbc + "UBLVersionID", "2.1"),
            new XElement(Cbc + "CustomizationID", "TR1.2"),
            new XElement(Cbc + "ProfileID", invoice.ProfileId),
            new XElement(Cbc + "ID", invoice.Number),
            new XElement(Cbc + "CopyIndicator", "false"),
            new XElement(Cbc + "UUID", invoice.Ettn.ToString("D")),
            new XElement(Cbc + "IssueDate", invoice.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(Cbc + "IssueTime", invoice.IssueTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement(Cbc + "InvoiceTypeCode", "SATIS"),
            invoice.Notes.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => new XElement(Cbc + "Note", n)),
            new XElement(Cbc + "DocumentCurrencyCode", currency),
            new XElement(Cbc + "LineCountNumeric", invoice.Lines.Count.ToString(CultureInfo.InvariantCulture)),
            new XElement(Cac + "AccountingSupplierParty", Party(invoice.Seller)),
            new XElement(Cac + "AccountingCustomerParty", Party(invoice.Buyer)),
            currency != "TRY" && invoice.ExchangeRate is { } rate
                ? new XElement(Cac + "PricingExchangeRate",
                    new XElement(Cbc + "SourceCurrencyCode", currency),
                    new XElement(Cbc + "TargetCurrencyCode", "TRY"),
                    new XElement(Cbc + "CalculationRate", rate.ToString("0.########", CultureInfo.InvariantCulture)),
                    invoice.ExchangeRateDate is { } rateDate ? new XElement(Cbc + "Date", rateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null)
                : null,
            TaxTotal(invoice.TaxTotal, currency, invoice.Lines.GroupBy(l => l.TaxRatePercent).OrderBy(g => g.Key)
                .Select(g => (Rate: g.Key, Net: g.Sum(l => l.Net), Tax: g.Sum(l => l.Tax)))),
            new XElement(Cac + "LegalMonetaryTotal",
                Amount("LineExtensionAmount", invoice.NetTotal + discountTotal, currency),
                Amount("TaxExclusiveAmount", invoice.NetTotal, currency),
                Amount("TaxInclusiveAmount", invoice.GrossTotal, currency),
                Amount("AllowanceTotalAmount", discountTotal, currency),
                Amount("PayableAmount", invoice.GrossTotal, currency)),
            invoice.Lines.OrderBy(l => l.Position).Select((l, index) => Line(l, index + 1, currency)));

        // XML 1.0'da geçersiz karakterler (denetim karakterleri, eşsiz vekil çiftleri) kullanıcı metninden ayıklanır; yoksa yazıcı hata verir.
        foreach (XText node in root.DescendantNodes().OfType<XText>())
        {
            node.Value = Clean(node.Value);
        }

        StringBuilder text = new();
        using (XmlWriter writer = XmlWriter.Create(new Utf8StringWriter(text), new XmlWriterSettings { Indent = false, Encoding = new UTF8Encoding(false) }))
        {
            new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
        }

        return text.ToString();
    }

    /// <summary>Metinden XML 1.0'da geçersiz karakterleri atar (sekme, satır başı ve satır sonu kalır).</summary>
    public static string Clean(string value)
    {
        if (value.All(XmlConvert.IsXmlChar))
        {
            return value;
        }

        StringBuilder clean = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (XmlConvert.IsXmlChar(value[i]))
            {
                clean.Append(value[i]);
            }
            else if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], value[i]))
            {
                clean.Append(value[i]).Append(value[++i]);
            }
        }

        return clean.ToString();
    }

    /// <summary>İçeriğin (UTF-8) SHA-256 özeti, küçük harfli onaltılık.</summary>
    public static string Sha256(string xml) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));

    /// <summary>Kalem iskonto tutarı: brüt kalem tutarı (miktar × birim fiyat, 2 hane) − iskonto sonrası tutar; eksiye düşmez.</summary>
    public static decimal DiscountOf(UblLine line) =>
        line.DiscountPercent <= 0m ? 0m : Math.Max(0m, decimal.Round(line.Quantity * line.UnitPrice, 2, MidpointRounding.AwayFromZero) - line.Net);

    private static XElement Party(UblParty party)
    {
        bool person = EDocumentRules.IsPersonTaxNumber(party.TaxNumber);
        (string first, string last) = SplitName(party.Name);
        return new XElement(Cac + "Party",
            new XElement(Cac + "PartyIdentification", new XElement(Cbc + "ID", new XAttribute("schemeID", person ? "TCKN" : "VKN"), party.TaxNumber)),
            new XElement(Cac + "PartyName", new XElement(Cbc + "Name", party.Name)),
            new XElement(Cac + "PostalAddress",
                new XElement(Cbc + "StreetName", party.Address ?? string.Empty),
                new XElement(Cbc + "CitySubdivisionName", party.District ?? string.Empty),
                new XElement(Cbc + "CityName", party.City ?? string.Empty),
                new XElement(Cac + "Country", new XElement(Cbc + "Name", "Türkiye"))),
            string.IsNullOrWhiteSpace(party.TaxOffice)
                ? null
                : new XElement(Cac + "PartyTaxScheme", new XElement(Cac + "TaxScheme", new XElement(Cbc + "Name", party.TaxOffice))),
            person ? new XElement(Cac + "Person", new XElement(Cbc + "FirstName", first), new XElement(Cbc + "FamilyName", last)) : null);
    }

    private static XElement Line(UblLine line, int id, string currency)
    {
        decimal discount = DiscountOf(line);
        return new XElement(Cac + "InvoiceLine",
            new XElement(Cbc + "ID", id.ToString(CultureInfo.InvariantCulture)),
            new XElement(Cbc + "InvoicedQuantity", new XAttribute("unitCode", UnitCode(line.UnitName)), Number(line.Quantity, "0.####")),
            Amount("LineExtensionAmount", line.Net, currency),
            discount > 0m
                ? new XElement(Cac + "AllowanceCharge",
                    new XElement(Cbc + "ChargeIndicator", "false"),
                    new XElement(Cbc + "MultiplierFactorNumeric", Number(line.DiscountPercent / 100m, "0.####")),
                    Amount("Amount", discount, currency),
                    Amount("BaseAmount", line.Net + discount, currency))
                : null,
            TaxTotal(line.Tax, currency, [(line.TaxRatePercent, line.Net, line.Tax)]),
            new XElement(Cac + "Item",
                string.IsNullOrWhiteSpace(line.Description) ? null : new XElement(Cbc + "Description", line.Description),
                new XElement(Cbc + "Name", line.Name)),
            new XElement(Cac + "Price", new XElement(Cbc + "PriceAmount", new XAttribute("currencyID", currency), Number(line.UnitPrice, "0.00##"))));
    }

    private static XElement TaxTotal(decimal total, string currency, IEnumerable<(decimal Rate, decimal Net, decimal Tax)> groups) =>
        new(Cac + "TaxTotal",
            Amount("TaxAmount", total, currency),
            groups.Select(g => new XElement(Cac + "TaxSubtotal",
                Amount("TaxableAmount", g.Net, currency),
                Amount("TaxAmount", g.Tax, currency),
                new XElement(Cbc + "Percent", Number(g.Rate, "0.##")),
                new XElement(Cac + "TaxCategory",
                    new XElement(Cac + "TaxScheme", new XElement(Cbc + "Name", "KDV"), new XElement(Cbc + "TaxTypeCode", VatCode))))));

    private static XElement Amount(string name, decimal value, string currency) =>
        new(Cbc + name, new XAttribute("currencyID", currency), value.ToString("0.00", CultureInfo.InvariantCulture));

    private static string Number(decimal value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    // Gerçek kişide ad ve soyad ayrı istenir: son sözcük soyad sayılır; tek sözcükse ikisi de aynıdır.
    private static (string First, string Last) SplitName(string name)
    {
        string trimmed = name.Trim();
        int split = trimmed.LastIndexOf(' ');
        return split <= 0 ? (trimmed, trimmed) : (trimmed[..split].Trim(), trimmed[(split + 1)..]);
    }

    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
