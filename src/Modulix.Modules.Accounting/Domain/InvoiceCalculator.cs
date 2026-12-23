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

    /// <summary>Kesilmiş faturanın ödeme durumu (dilim 2).</summary>
    public static class PaymentStatuses
    {
        public const string Unpaid = "unpaid";
        public const string Partial = "partial";
        public const string Paid = "paid";
    }

    /// <summary>
    /// Ödeme durumu: yalnızca kesilmiş faturada vardır (taslak ve iptalde null). İade edilen tutar ödenmiş gibi kapanış sayılır
    /// (kalan açık tutar = genel toplam − ödenen − iade).
    /// </summary>
    public static string? PaymentStatus(string status, decimal grossTotal, decimal paidAmount, decimal returnedAmount = 0m)
    {
        decimal settled = paidAmount + returnedAmount;
        return status != Invoice.Statuses.Issued ? null
            : settled >= grossTotal ? PaymentStatuses.Paid
            : settled > 0m ? PaymentStatuses.Partial
            : PaymentStatuses.Unpaid;
    }

    /// <summary>İade türü mü (satıştan iade, alıştan iade)? Bilinmeyen tür açık hatadır.</summary>
    public static bool IsReturnKind(string kind) => kind switch
    {
        Invoice.Kinds.Sales or Invoice.Kinds.Purchase => false,
        Invoice.Kinds.SalesReturn or Invoice.Kinds.PurchaseReturn => true,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen fatura türü."),
    };

    /// <summary>
    /// Belgenin cari bakiyeye etkisinin işareti (pozitif: cari bize borçlu): satış +, alış −, satıştan iade − (müşteri alacağı düşer), alıştan iade +
    /// (tedarikçi borcu düşer). Ekstre ve cari bakiye aynı yardımcıyı kullanır; bakiye ekstre toplamına eşit kalır.
    /// </summary>
    public static int BalanceSign(string kind) => kind switch
    {
        Invoice.Kinds.Sales => 1,
        Invoice.Kinds.Purchase => -1,
        Invoice.Kinds.SalesReturn => -1,
        Invoice.Kinds.PurchaseReturn => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Bilinmeyen fatura türü."),
    };

    /// <summary>İadenin bağlanacağı asıl faturanın türü.</summary>
    public static string OriginalKindOf(string returnKind) => returnKind switch
    {
        Invoice.Kinds.SalesReturn => Invoice.Kinds.Sales,
        Invoice.Kinds.PurchaseReturn => Invoice.Kinds.Purchase,
        _ => throw new ArgumentOutOfRangeException(nameof(returnKind), returnKind, "Bilinmeyen iade türü."),
    };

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

/// <summary>Asıl faturanın bir kaleminin iade hesabı girdisi.</summary>
public sealed record ReturnOriginalLine(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent, decimal Net, decimal Tax, decimal Gross);

/// <summary>Bir asıl kaleme karşı kesilmiş (iptal edilmemiş) iadelerin toplamı.</summary>
public sealed record ReturnedSoFar(decimal Quantity, decimal Net, decimal Tax, decimal Gross)
{
    public static ReturnedSoFar None { get; } = new(0m, 0m, 0m, 0m);
}

/// <summary>
/// İade kalemi hesabı (dilim 4). Fiyat, iskonto ve KDV asıl kalemden gelir; yalnızca miktar değişir. Kalanın (asıl miktar − önceki iadeler)
/// tamamı iade ediliyorsa tutar asıl tutardan önceki iadelerin düşülmesiyle bulunur: kuruş yuvarlama farkı kalmaz ve tam iade asıl toplamlara
/// birebir eşit olur.
/// </summary>
public static class ReturnRules
{
    /// <summary>Kalem için iade edilebilecek kalan miktar.</summary>
    public static decimal Remaining(ReturnOriginalLine original, ReturnedSoFar previous) => Math.Max(0m, original.Quantity - previous.Quantity);

    /// <summary>Kalan miktarı aşan iade mi?</summary>
    public static bool ExceedsRemaining(ReturnOriginalLine original, ReturnedSoFar previous, decimal quantity) =>
        quantity > Remaining(original, previous);

    public static LineAmounts Amounts(ReturnOriginalLine original, ReturnedSoFar previous, decimal quantity)
    {
        if (quantity == Remaining(original, previous))
        {
            return new LineAmounts(
                Math.Max(0m, original.Net - previous.Net), Math.Max(0m, original.Tax - previous.Tax), Math.Max(0m, original.Gross - previous.Gross));
        }

        InvoiceTotals one = InvoiceCalculator.Calculate([new InvoiceLineInput(quantity, original.UnitPrice, original.DiscountPercent, original.TaxRatePercent)]);
        return one.Lines[0];
    }

    /// <summary>Kesilmiş iadelerin genel toplamı asıl faturanın genel toplamını aşamaz.</summary>
    public static bool ExceedsOriginalTotal(decimal originalGross, decimal alreadyReturned, decimal thisReturn) =>
        alreadyReturned + thisReturn > originalGross;
}

/// <summary>Tahsilat ve ödeme kuralları (dilim 2): otomatik eşleme ve iptal denetimi.</summary>
public static class PaymentRules
{
    /// <summary>
    /// Tutarı verilen sırayla (çağıran vadesi en eski faturayı önce verir) faturaların açık tutarına dağıtır; açık tutarı sıfır olan atlanır,
    /// tutar bitince durur. Kalan tutar eşlenmez (avans).
    /// </summary>
    public static Dictionary<Guid, decimal> AutoAllocate(decimal amount, IEnumerable<(Guid InvoiceId, decimal Open)> invoices)
    {
        Dictionary<Guid, decimal> plan = [];
        decimal remaining = amount;
        foreach ((Guid invoiceId, decimal open) in invoices)
        {
            if (remaining <= 0m)
            {
                break;
            }

            if (open <= 0m || plan.ContainsKey(invoiceId))
            {
                continue;
            }

            decimal part = Math.Min(open, remaining);
            plan[invoiceId] = part;
            remaining -= part;
        }

        return plan;
    }

    /// <summary>Yalnızca kayıtlı tahsilat/ödeme iptal edilir; gerekçe zorunludur. Uygunsa null; değilse alan ve ileti.</summary>
    public static (string Field, ServerMessage Message)? CanCancel(string status, string? reason)
    {
        if (status != Payment.Statuses.Recorded)
        {
            return ("status", AccountingMessages.Payment.AlreadyCancelled);
        }

        string text = reason?.Trim() ?? string.Empty;
        return text.Length is < Payment.ReasonMinLength or > Payment.ReasonMaxLength
            ? ("reason", AccountingMessages.Payment.ReasonLength(Payment.ReasonMinLength, Payment.ReasonMaxLength))
            : null;
    }
}

/// <summary>
/// İadeden doğan para iadesi kuralı. Asıl faturada ödenen + iade edilen tutar genel toplamı aşıyorsa aradaki fark geri ödenebilir; bu fark
/// faturanın bütün iadelerinin ortak havuzudur. Bir iadeden geri ödenebilecek tutar, iadenin henüz geri ödenmemiş kısmı ile havuzdan kalanın
/// küçüğüdür. Hiç ödenmemiş faturanın iadesinden para iadesi yapılmaz.
/// </summary>
public static class RefundRules
{
    /// <summary>Asıl faturanın fazla ödenen (geri ödenebilecek) tutarı.</summary>
    public static decimal Surplus(decimal originalGross, decimal originalPaid, decimal originalReturned) =>
        Math.Max(0m, originalPaid + originalReturned - originalGross);

    /// <summary><paramref name="refundedOnOriginal"/>: asıl faturanın bütün iadelerinden (bu iade dahil) geri ödenen toplam.</summary>
    public static decimal Refundable(decimal returnGross, decimal refundedOnReturn, decimal surplus, decimal refundedOnOriginal) =>
        Math.Max(0m, Math.Min(returnGross - refundedOnReturn, surplus - refundedOnOriginal));
}
