using System.Globalization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Endpoints;
using Modulix.Modules.Crm.Quotes;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Teklif kalemleri, belge şablonu için (ADR-0066 dilim d4). Satır kümesi ve sırası müşteri PDF'iyle aynıdır
/// (<see cref="QuoteDocumentComposer"/>); teklifin canlı kalemlerinden kurulur, taslakta da çalışır. Kaynak yalnız belge satırıdır
/// (<see cref="QuoteSnapshotLine"/>): maliyet, iç not ve ek ücret hesap açıklaması değerlerde yoktur.
/// </summary>
internal sealed class CrmQuoteLineItems(QuoteReader reader) : IRecordLineItems
{
    private static readonly IReadOnlyList<RecordLineField> LineFields =
    [
        Field("sira", "Sıra"),
        Field("grup", "Grup"),
        Field("kod", "Ürün kodu"),
        Field("urun", "Ürün / hizmet"),
        Field("aciklama", "Açıklama"),
        Field("ozellikler", "Özellikler"),
        Field("miktar", "Miktar"),
        Field("birim", "Birim"),
        Field("birimFiyat", "Birim fiyat"),
        Field("indirim", "İndirim"),
        Field("kdvOrani", "KDV oranı"),
        Field("tutar", "Tutar (KDV hariç)"),
        Field("periyot", "Yinelenme dönemi"),
    ];

    public string EntityKey => CrmModule.Entities.Quote;

    public IReadOnlyList<RecordLineField> Fields => LineFields;

    public async Task<RecordLineSet?> ReadAsync(RecordRef record, LocalizedTexts texts, CancellationToken cancellationToken)
    {
        if (record.EntityKey != EntityKey || await reader.QuoteAsync(record.Id, cancellationToken) is not { } quote)
        {
            return null;
        }

        List<QuoteLine> lines = await reader.LinesAsync(quote.Id, cancellationToken);
        ILookup<Guid, QuoteLinePropertyValue> properties =
            (await reader.PropertyValuesAsync(quote.Id, cancellationToken)).ToLookup(v => v.QuoteLineId);
        return Build(QuoteDocumentComposer.Compose(lines, properties), quote.Currency, texts);
    }

    internal static RecordLineSet Build(ComposedQuoteLines composed, string currency, LocalizedTexts texts)
    {
        List<IReadOnlyDictionary<string, string>> lines = [.. composed.Lines.Select((line, index) => Values(line, index + 1, currency, texts))];
        // Belgede grup alt toplamı yoktur; gruba dahil edilen ek ücret de görünmediği için aynı not yazılır.
        string? note = composed.IncludesUnlistedCharges || composed.GroupSubtotals.Count > 0
            ? texts.Get("crm.public-quote.unlisted-charges-note")
            : null;
        return new RecordLineSet(lines, note);
    }

    private static RecordLineField Field(string name, string label) => new(name, label, "crm.quote-line-field." + name);

    private static Dictionary<string, string> Values(QuoteSnapshotLine line, int index, string currency, LocalizedTexts texts)
    {
        string? role = QuotePdf.RoleLabel(line, texts);
        IEnumerable<string> properties = LinePropertySnapshot.Normalize(line.Properties).Select(p =>
            $"{p.Name}: {LinePropertySnapshot.DisplayValue(p.DataType, p.Value, p.OptionLabel, texts.Get("common.yes"), texts.Get("common.no"))}");
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sira"] = index.ToString(CultureInfo.InvariantCulture),
            ["grup"] = line.GroupName ?? string.Empty,
            ["kod"] = line.Code ?? string.Empty,
            ["urun"] = role is null ? line.Name : $"{line.Name}\n{role}",
            ["aciklama"] = line.Description ?? string.Empty,
            ["ozellikler"] = string.Join("\n", properties),
            ["miktar"] = line.Quantity.ToString("#,0.####", QuotePdf.Numbers),
            ["birim"] = line.Unit ?? string.Empty,
            ["birimFiyat"] = QuotePdf.Money(line.UnitPrice, currency),
            ["indirim"] = QuotePdf.DiscountText(line),
            ["kdvOrani"] = $"%{line.TaxRatePercent.ToString("0.##", QuotePdf.Numbers)}",
            ["tutar"] = line.Included ? QuotePdf.Money(line.Net, currency) : "—",
            ["periyot"] = line.RecurringPeriod is { Length: > 0 } period ? QuotePdf.PeriodLabel(period, texts) : string.Empty,
        };
    }
}
