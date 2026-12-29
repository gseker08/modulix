using System.Text.Json;
using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Teklifin bir döneminin (tek seferlik ya da aylık gibi) tutarları; hepsi aynı dönemin kalemlerinden gelir.</summary>
public sealed record QuotePeriodTotal(string? Period, decimal List, decimal Discount, decimal Net, decimal Tax, decimal Gross, decimal Volume = 0m, decimal Policy = 0m);

/// <summary>
/// Teklif özetini döneme böler. Sunucudaki liste toplamı ve indirim bütün kalemleri, net/vergi/genel toplam ise yalnızca tek seferlik kalemleri içerir;
/// özet ikisini alt alta gösterince liste − indirim net tutara eşit çıkmaz. Hesap sunucununkidir, burada yalnızca gösterim için ayrılır.
/// </summary>
public static class QuotePeriodTotals
{
    /// <summary>Tek seferlik tutarlar: toplam liste ve indirimden tekrarlayan kalemlerin payı düşülür.</summary>
    public static QuotePeriodTotal OneTime(QuoteDto quote, IReadOnlyCollection<QuoteLineDto> lines)
    {
        var recurring = lines.Where(l => l.Included && !string.IsNullOrEmpty(l.RecurringPeriod)).ToList();
        return new QuotePeriodTotal(null, quote.ListTotal - recurring.Sum(l => l.ListAmount), quote.DiscountTotal - recurring.Sum(Discount),
            quote.NetTotal, quote.TaxTotal, quote.GrossTotal,
            lines.Where(l => l.Included && string.IsNullOrEmpty(l.RecurringPeriod)).Sum(l => l.VolumeDiscount),
            lines.Where(l => l.Included && string.IsNullOrEmpty(l.RecurringPeriod)).Sum(l => l.PolicyDiscount));
    }

    /// <summary>Tekrarlayan dönemler, sunucunun özetindeki sırayla.</summary>
    public static IReadOnlyList<QuotePeriodTotal> Recurring(QuoteDto quote, IReadOnlyCollection<QuoteLineDto> lines)
    {
        if (string.IsNullOrWhiteSpace(quote.RecurringSummary))
        {
            return [];
        }

        using JsonDocument document = JsonDocument.Parse(quote.RecurringSummary);
        var totals = new List<QuotePeriodTotal>();
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            string period = item.GetProperty("period").GetString() ?? string.Empty;
            var own = lines.Where(l => l.Included && l.RecurringPeriod == period).ToList();
            totals.Add(new QuotePeriodTotal(period, own.Sum(l => l.ListAmount), own.Sum(Discount),
                item.GetProperty("net").GetDecimal(), item.GetProperty("tax").GetDecimal(), item.GetProperty("gross").GetDecimal(),
                own.Sum(l => l.VolumeDiscount), own.Sum(l => l.PolicyDiscount)));
        }

        return totals;
    }

    /// <summary>Satırın hacim ve politika dışındaki indirimi (elle satır indirimi ve belge indirimi payı).</summary>
    public static decimal OtherDiscount(QuoteLineDto line) => Discount(line) - line.VolumeDiscount - line.PolicyDiscount;

    private static decimal Discount(QuoteLineDto line) => line.LineDiscount + line.DocumentDiscountShare;
}
