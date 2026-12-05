using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Pricing;

namespace Modulix.Modules.Accounting.Domain;

/// <summary>Bir kalemin hesap girdisi (doğrulanmış).</summary>
public sealed record InvoiceLineInput(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent);

/// <summary>Fatura toplamları: satır tutarları ve belge toplamı (yuvarlanmış satırların toplamı).</summary>
public sealed record InvoiceTotals(IReadOnlyList<LineAmounts> Lines, decimal Net, decimal Tax, decimal Gross);

/// <summary>
/// Fatura tutar hesabı. Satır düzeyinde yuvarlanır (2 hane, sıfırdan uzağa; Core <see cref="LineTotals"/>); belge toplamı yuvarlanmış satırların
/// toplamıdır, böylece satırlar ile belge her zaman tutar. Fiyatlar KDV hariçtir. Satır iskontosu yüzde olarak uygulanır.
/// </summary>
public static class InvoiceCalculator
{
    public static InvoiceTotals Calculate(IEnumerable<InvoiceLineInput> lines)
    {
        List<LineAmounts> amounts = [];
        foreach (InvoiceLineInput line in lines)
        {
            decimal gross = line.Quantity * line.UnitPrice;
            decimal afterDiscount = gross - (gross * line.DiscountPercent / 100m);
            amounts.Add(LineTotals.Calculate(afterDiscount, line.TaxRatePercent, priceIncludesTax: false));
        }

        LineAmounts total = LineTotals.Sum(amounts);
        return new InvoiceTotals(amounts, total.Net, total.Tax, total.Gross);
    }

    /// <summary>Belge tutarının TRY karşılığı (kurla çarpılıp yuvarlanır).</summary>
    public static decimal ToLocal(decimal amount, decimal rate) => MoneyRounding.Round(amount * rate);
}

/// <summary>Faturanın durum ve içerik kuralları; kayıt deposu ve iş akışı ortak kullanır, birim testle denetlenir.</summary>
public static class InvoiceRules
{
    /// <summary>Türkiye KDV oranları (dilim 1: sabit liste; vergi oranının Core'a taşınması ADR-0049 dilim 5b).</summary>
    public static IReadOnlyList<decimal> TaxRates { get; } = [0m, 1m, 10m, 20m];

    public const string LocalCurrency = "TRY";

    public static bool IsValidTaxRate(decimal rate) => TaxRates.Contains(rate);

    /// <summary>Taslak dışındaki fatura düzenlenemez ve silinemez.</summary>
    public static bool IsEditable(string status) => status == Invoice.Statuses.Draft;

    /// <summary>Kesilebilir mi? Kesim öncesi denetimler: durum, kalem, tarih. Uygunsa null; değilse alan ve ileti.</summary>
    public static (string Field, ServerMessage Message)? CanIssue(string status, int lineCount, DateOnly invoiceDate, DateOnly today)
    {
        if (status != Invoice.Statuses.Draft)
        {
            return ("status", AccountingMessages.Invoice.NotDraft);
        }

        if (lineCount == 0)
        {
            return ("lines", AccountingMessages.Invoice.NoLines);
        }

        // Numara yılı kesim anındaki firma yılıdır; başka yılın ya da ileri tarihli fatura bu seride kesilmez.
        if (invoiceDate > today)
        {
            return ("invoiceDate", AccountingMessages.Invoice.DateInFuture);
        }

        if (invoiceDate.Year != today.Year)
        {
            return ("invoiceDate", AccountingMessages.Invoice.DateOtherYear);
        }

        return null;
    }

    /// <summary>Yalnızca kesilmiş fatura iptal edilir; taslak silinir, iptal edilmiş fatura yeniden iptal edilmez.</summary>
    public static (string Field, ServerMessage Message)? CanCancel(string status, string? reason)
    {
        if (status != Invoice.Statuses.Issued)
        {
            return ("status", status == Invoice.Statuses.Draft ? AccountingMessages.Invoice.DraftNotCancellable : AccountingMessages.Invoice.AlreadyCancelled);
        }

        string text = reason?.Trim() ?? string.Empty;
        return text.Length is < Invoice.ReasonMinLength or > Invoice.ReasonMaxLength
            ? ("reason", AccountingMessages.Invoice.ReasonLength(Invoice.ReasonMinLength, Invoice.ReasonMaxLength))
            : null;
    }
}
