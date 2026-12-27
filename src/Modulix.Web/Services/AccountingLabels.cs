using System.Globalization;
using Modulix.Shared.Accounting;
using Modulix.Shared.Records;

namespace Modulix.Web.Services;

/// <summary>Muhasebe ekranlarının etiket, rozet ve biçim kuralları. Rozet tonları yalnızca mevcut tasarım sınıflarından seçilir.</summary>
public static class AccountingLabels
{
    public const string Draft = "draft";
    public const string Issued = "issued";
    public const string Cancelled = "cancelled";

    /// <summary>Fatura durumları (sunucudaki seçim listesiyle aynı anahtarlar); etiket etkin dilde.</summary>
    public static IReadOnlyList<(string Key, string Label)> InvoiceStatuses =>
    [
        (Draft, Texts.Get("accounting.invoice.status.draft")),
        (Issued, Texts.Get("accounting.invoice.status.issued")),
        (Cancelled, Texts.Get("accounting.invoice.status.cancelled")),
    ];

    public static IReadOnlyList<(string Key, string Label)> AccountStatuses =>
    [
        ("active", Texts.Get("accounting.account.status.active")),
        ("passive", Texts.Get("accounting.account.status.passive")),
    ];

    /// <summary>Bakiye şeridinde gösterilecek cariler: bakiyesi boş (görme yetkisi yok) olan yer almaz; sıfır bakiye gösterilir.</summary>
    public static IReadOnlyList<RecordResponse> WithBalance(IEnumerable<RecordResponse> accounts) =>
        [.. accounts.Where(a => a.Values["balance"] is not null)];

    public static string InvoiceStatus(string? key) => InvoiceStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string AccountStatus(string? key) => AccountStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Kesilmiş başarı tonu, taslak ikincil ton, iptal kayıp tonu.</summary>
    public static string InvoiceBadge(string? key) => key switch
    {
        Issued => "status-customer",
        Cancelled => "stage-lost",
        _ => "stage-proposal",
    };

    public static string AccountBadge(string? key) => key == "passive" ? "status-inactive" : "status-customer";

    /// <summary>Carinin rolleri: "Müşteri", "Tedarikçi" ya da ikisi.</summary>
    public static string Roles(RecordResponse account)
    {
        List<string> roles = [];
        if (Flag(account, "isCustomer"))
        {
            roles.Add(Texts.Get("accounting.account.role.customer"));
        }

        if (Flag(account, "isSupplier"))
        {
            roles.Add(Texts.Get("accounting.account.role.supplier"));
        }

        return roles.Count == 0 ? "—" : string.Join(", ", roles);
    }

    public static bool Flag(RecordResponse record, string field) => record.Values[field]?.GetValue<bool>() == true;

    public static decimal? Amount(RecordResponse record, string field) => record.Values[field]?.GetValue<decimal>();

    /// <summary>Tutar, Türkçe sayı gösterimi ve para birimiyle (2 hane); boşsa "—".</summary>
    public static string Money(decimal? amount, string? currency) =>
        amount is { } a ? $"{a.ToString("N2", Regional.Numbers)} {currency}".Trim() : "—";

    public static string Date(string? iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day.ToString(Regional.DatePattern, CultureInfo.InvariantCulture)
            : "—";

    public const string Recorded = "recorded";

    /// <summary>Tahsilat/ödeme durumları (dilim 2).</summary>
    public static IReadOnlyList<(string Key, string Label)> PaymentStatuses =>
    [
        (Recorded, Texts.Get("accounting.payment.status.recorded")),
        (Cancelled, Texts.Get("accounting.payment.status.cancelled")),
    ];

    /// <summary>Ödeme yöntemleri (sunucudaki <c>Payment.Methods</c> ile aynı anahtarlar).</summary>
    public static IReadOnlyList<(string Key, string Label)> PaymentMethods =>
    [
        ("bank", Texts.Get("accounting.payment.method.bank")),
        ("cash", Texts.Get("accounting.payment.method.cash")),
        ("card", Texts.Get("accounting.payment.method.card")),
        ("check", Texts.Get("accounting.payment.method.check")),
        ("other", Texts.Get("accounting.payment.method.other")),
    ];

    public static string PaymentStatus(string? key) => PaymentStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string PaymentMethod(string? key) => PaymentMethods.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string PaymentBadge(string? key) => key == Cancelled ? "stage-lost" : "status-customer";

    /// <summary>Kesilmiş faturanın ödeme durumu: ödenmedi, kısmi, ödendi.</summary>
    public static string InvoicePaymentStatus(string? key) => key switch
    {
        "unpaid" => Texts.Get("accounting.invoice.payment.unpaid"),
        "partial" => Texts.Get("accounting.invoice.payment.partial"),
        "paid" => Texts.Get("accounting.invoice.payment.paid"),
        _ => "—",
    };

    /// <summary>Ödendi başarı tonu, kısmi ikincil ton, ödenmedi uyarı tonu.</summary>
    public static string InvoicePaymentBadge(string? key) => key switch
    {
        "paid" => "status-customer",
        "partial" => "stage-proposal",
        _ => "stage-lost",
    };

    /// <summary>Yevmiye tutarlarının para birimi (sunucudaki yerel para birimi).</summary>
    public const string LocalCurrency = "TRY";

    public const string Posted = "posted";
    public const string Reversed = "reversed";

    /// <summary>Yevmiye fişi durumları (dilim 3).</summary>
    public static IReadOnlyList<(string Key, string Label)> JournalStatuses =>
    [
        (Draft, Texts.Get("accounting.journal.status.draft")),
        (Posted, Texts.Get("accounting.journal.status.posted")),
        (Reversed, Texts.Get("accounting.journal.status.reversed")),
    ];

    /// <summary>Fişin kaynağı (sunucudaki <c>JournalEntry.Sources</c> ile aynı anahtarlar).</summary>
    public static IReadOnlyList<(string Key, string Label)> JournalSources =>
    [
        ("manual", Texts.Get("accounting.journal.source.manual")),
        ("sales-invoice", Texts.Get("accounting.journal.source.sales-invoice")),
        ("purchase-invoice", Texts.Get("accounting.journal.source.purchase-invoice")),
        ("receipt", Texts.Get("accounting.journal.source.receipt")),
        ("disbursement", Texts.Get("accounting.journal.source.disbursement")),
        ("sales-refund", Texts.Get("accounting.journal.source.sales-refund")),
        ("purchase-refund", Texts.Get("accounting.journal.source.purchase-refund")),
        ("sales-return", Texts.Get("accounting.journal.source.sales-return")),
        ("purchase-return", Texts.Get("accounting.journal.source.purchase-return")),
        ("payroll", Texts.Get("accounting.journal.source.payroll")),
        ("hr-expense", Texts.Get("accounting.journal.source.hr-expense")),
        ("hr-expense-payment", Texts.Get("accounting.journal.source.hr-expense-payment")),
        ("trip-expense", Texts.Get("accounting.journal.source.trip-expense")),
        ("fleet-maintenance", Texts.Get("accounting.journal.source.fleet-maintenance")),
        ("payroll-payment", Texts.Get("accounting.journal.source.payroll-payment")),
        ("reversal", Texts.Get("accounting.journal.source.reversal")),
        ("fx-revaluation", Texts.Get("accounting.journal.source.fx-revaluation")),
        ("fx-revaluation-reversal", Texts.Get("accounting.journal.source.fx-revaluation-reversal")),
    ];

    public static string JournalStatus(string? key) => JournalStatuses.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    public static string JournalSource(string? key) => JournalSources.FirstOrDefault(s => s.Key == key).Label ?? key ?? string.Empty;

    /// <summary>Kesinleşti başarı tonu, taslak ikincil ton, ters kaydı alındı kayıp tonu.</summary>
    public static string JournalBadge(string? key) => key switch
    {
        Posted => "status-customer",
        Reversed => "stage-lost",
        _ => "stage-proposal",
    };

    /// <summary>Fişin başlığı: numarası, taslakta "Taslak fiş".</summary>
    public static string JournalTitle(RecordResponse entry) =>
        entry.Values["number"]?.GetValue<string>() is { Length: > 0 } number ? number : Texts.Get("accounting.journal.draft-title");

    /// <summary>Otomatik fişin kaynak belgesinin ekran adresi; elle fişte ve ters kayıtta null.</summary>
    public static string? JournalSourceRoute(RecordResponse entry)
    {
        string? id = entry.Values["sourceId"]?.GetValue<string>();
        string? route = entry.Values["source"]?.GetValue<string>() switch
        {
            "sales-invoice" => "muhasebe/satis-faturalari",
            "purchase-invoice" => "muhasebe/alis-faturalari",
            "receipt" => "muhasebe/tahsilatlar",
            "disbursement" => "muhasebe/odemeler",
            "sales-refund" => "muhasebe/satis-para-iadeleri",
            "purchase-refund" => "muhasebe/alis-para-iadeleri",
            _ => null,
        };
        return id is null || route is null ? null : $"{route}/{id}";
    }

    /// <summary>Satış ve alış faturasının adres ve anahtarları.</summary>
    public static InvoiceKind KindOf(bool purchase) => purchase ? InvoiceKind.Purchase : InvoiceKind.Sales;

    /// <summary>e-belge durumları (sunucudaki <c>EDocument.Statuses</c> ile aynı anahtarlar).</summary>
    public static string EDocumentStatus(string? key) => key is null ? string.Empty : Texts.GetOr("accounting.edoc.status." + key, key);

    /// <summary>Kabul başarı, ret/hata/iptal kayıp, yoldaki belge ikincil ton.</summary>
    public static string EDocumentBadge(string? key) => key switch
    {
        "accepted" => "status-customer",
        "rejected" or "failed" => "stage-lost",
        "cancelled" => "status-inactive",
        _ => "stage-proposal",
    };

    public static IReadOnlyList<(string Key, string Label)> EDocumentScenarios =>
    [
        ("basic", Texts.Get("accounting.edoc.scenario.basic")),
        ("commercial", Texts.Get("accounting.edoc.scenario.commercial")),
    ];

    /// <summary>"e-Fatura (Ticari)" ya da "e-Arşiv".</summary>
    public static string EDocumentKind(string? kind, string? scenario)
    {
        string name = kind == "e-invoice" ? Texts.Get("accounting.edoc.kind.e-invoice") : Texts.Get("accounting.edoc.kind.e-archive");
        return kind == "e-invoice" && EDocumentScenarios.FirstOrDefault(s => s.Key == scenario).Label is { Length: > 0 } label ? $"{name} ({label})" : name;
    }

    /// <summary>Zaman damgası firma saat diliminde ve bölge biçiminde.</summary>
    public static string Moment(System.Text.Json.Nodes.JsonNode? value) =>
        value is not null && DateTimeOffset.TryParse(value.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at)
            ? Regional.ToTenant(at).ToString($"{Regional.DatePattern} {Regional.TimePattern}", CultureInfo.InvariantCulture)
            : "—";
}

/// <summary>Fatura türünün arayüz bilgileri: kayıt türü, adres, izinler ve metin anahtarları.</summary>
public sealed record InvoiceKind(
    bool IsPurchase, string EntityKey, string Route, string ActionSegment, string Read, string Write, string Issue, string Cancel,
    string AccountLookup, string OwnerLookup, string FeatureKey, string TextPrefix, bool IsReturn = false)
{
    public static InvoiceKind Sales { get; } = new(
        false, AccountingAccess.SalesInvoiceEntityKey, "muhasebe/satis-faturalari", "sales-invoices", AccountingAccess.SalesInvoicesRead,
        AccountingAccess.SalesInvoicesWrite, AccountingAccess.SalesInvoicesIssue, AccountingAccess.SalesInvoicesCancel,
        AccountingAccess.SalesInvoiceAccountLookup, AccountingAccess.SalesInvoiceOwnerLookup, AccountingAccess.SalesInvoicesFeature, "accounting.sales");

    public static InvoiceKind Purchase { get; } = new(
        true, AccountingAccess.PurchaseInvoiceEntityKey, "muhasebe/alis-faturalari", "purchase-invoices", AccountingAccess.PurchaseInvoicesRead,
        AccountingAccess.PurchaseInvoicesWrite, AccountingAccess.PurchaseInvoicesIssue, AccountingAccess.PurchaseInvoicesCancel,
        AccountingAccess.PurchaseInvoiceAccountLookup, AccountingAccess.PurchaseInvoiceOwnerLookup, AccountingAccess.PurchaseInvoicesFeature, "accounting.purchase");

    public static InvoiceKind SalesReturn { get; } = new(
        false, AccountingAccess.SalesReturnEntityKey, "muhasebe/satis-iadeleri", "sales-returns", AccountingAccess.SalesReturnsRead,
        AccountingAccess.SalesReturnsWrite, AccountingAccess.SalesReturnsIssue, AccountingAccess.SalesReturnsCancel,
        AccountingAccess.SalesReturnAccountLookup, AccountingAccess.SalesReturnOwnerLookup, AccountingAccess.SalesReturnsFeature, "accounting.sales-return", true);

    public static InvoiceKind PurchaseReturn { get; } = new(
        true, AccountingAccess.PurchaseReturnEntityKey, "muhasebe/alis-iadeleri", "purchase-returns", AccountingAccess.PurchaseReturnsRead,
        AccountingAccess.PurchaseReturnsWrite, AccountingAccess.PurchaseReturnsIssue, AccountingAccess.PurchaseReturnsCancel,
        AccountingAccess.PurchaseReturnAccountLookup, AccountingAccess.PurchaseReturnOwnerLookup, AccountingAccess.PurchaseReturnsFeature, "accounting.purchase-return", true);

    /// <summary>Adresten türü bulur (satış, alış, satıştan iade, alıştan iade).</summary>
    public static InvoiceKind FromUri(string uri) =>
        uri.Contains("/satis-iadeleri", StringComparison.Ordinal) ? SalesReturn
        : uri.Contains("/alis-iadeleri", StringComparison.Ordinal) ? PurchaseReturn
        : uri.Contains("/alis-faturalari", StringComparison.Ordinal) ? Purchase
        : Sales;

    /// <summary>Asıl faturanın iade türü (iade türlerinde ve diğerlerinde null).</summary>
    public InvoiceKind? ReturnKind => IsReturn ? null : IsPurchase ? PurchaseReturn : SalesReturn;

    /// <summary>İadenin asıl fatura türü (asıl faturalarda null).</summary>
    public InvoiceKind? OriginalKind => !IsReturn ? null : IsPurchase ? Purchase : Sales;

    /// <summary>Karşı tarafın belge numarası alanı (<c>supplierDocumentNo</c>) var mı: alış faturasında tedarikçinin, satıştan iadede müşterinin belgesi.</summary>
    public bool HasDocumentNo => IsReturn ? !IsPurchase : IsPurchase;

    /// <summary>Başlıkta ve bağlantıda kullanılan numara alanı: karşı tarafın belge no (alış faturası, satıştan iade) ya da bizim seri numaramız (satış faturası, alıştan iade).</summary>
    public string NumberField => HasDocumentNo ? "supplierDocumentNo" : "number";

    /// <summary>Türün metni (ör. <c>accounting.sales.title</c>).</summary>
    public string Text(string name, params object?[] args) => Texts.Get($"{TextPrefix}.{name}", args);
}

/// <summary>
/// Tahsilat (müşteriden), ödeme (tedarikçiye) ve iadeden doğan para iadelerinin arayüz bilgileri: kayıt türü, adres, izinler, bağlanan belge
/// türü (faturada tahsilat/ödeme, iade faturasında para iadesi) ve metin anahtarları.
/// </summary>
public sealed record PaymentKind(
    bool IsSupplierSide, bool IsRefund, string EntityKey, string Route, string ActionSegment, string Read, string Write, string Cancel,
    string AccountLookup, string OwnerLookup, string InvoiceEntityKey, string InvoiceRoute, string TextPrefix)
{
    public static PaymentKind Receipt { get; } = new(
        false, false, AccountingAccess.ReceiptEntityKey, "muhasebe/tahsilatlar", "receipts", AccountingAccess.ReceiptsRead, AccountingAccess.ReceiptsWrite,
        AccountingAccess.ReceiptsCancel, AccountingAccess.ReceiptAccountLookup, AccountingAccess.ReceiptOwnerLookup, AccountingAccess.SalesInvoiceEntityKey,
        "muhasebe/satis-faturalari", "accounting.receipts");

    public static PaymentKind Disbursement { get; } = new(
        true, false, AccountingAccess.DisbursementEntityKey, "muhasebe/odemeler", "disbursements", AccountingAccess.DisbursementsRead,
        AccountingAccess.DisbursementsWrite, AccountingAccess.DisbursementsCancel, AccountingAccess.DisbursementAccountLookup,
        AccountingAccess.DisbursementOwnerLookup, AccountingAccess.PurchaseInvoiceEntityKey, "muhasebe/alis-faturalari", "accounting.disbursements");

    public static PaymentKind SalesRefund { get; } = new(
        false, true, AccountingAccess.SalesRefundEntityKey, "muhasebe/satis-para-iadeleri", "sales-refunds", AccountingAccess.SalesRefundsRead,
        AccountingAccess.SalesRefundsWrite, AccountingAccess.SalesRefundsCancel, AccountingAccess.SalesRefundAccountLookup,
        AccountingAccess.SalesRefundOwnerLookup, AccountingAccess.SalesReturnEntityKey, "muhasebe/satis-iadeleri", "accounting.sales-refunds");

    public static PaymentKind PurchaseRefund { get; } = new(
        true, true, AccountingAccess.PurchaseRefundEntityKey, "muhasebe/alis-para-iadeleri", "purchase-refunds", AccountingAccess.PurchaseRefundsRead,
        AccountingAccess.PurchaseRefundsWrite, AccountingAccess.PurchaseRefundsCancel, AccountingAccess.PurchaseRefundAccountLookup,
        AccountingAccess.PurchaseRefundOwnerLookup, AccountingAccess.PurchaseReturnEntityKey, "muhasebe/alis-iadeleri", "accounting.purchase-refunds");

    /// <summary>Adresten türü bulur.</summary>
    public static PaymentKind FromUri(string uri) =>
        uri.Contains("/satis-para-iadeleri", StringComparison.Ordinal) ? SalesRefund
        : uri.Contains("/alis-para-iadeleri", StringComparison.Ordinal) ? PurchaseRefund
        : uri.Contains("/odemeler", StringComparison.Ordinal) ? Disbursement
        : Receipt;

    /// <summary>
    /// Bağlanan belgenin numara alanı: karşı tarafın belge no (alış faturası, satıştan iade) ya da bizim seri numaramız (satış faturası,
    /// alıştan iade).
    /// </summary>
    public string DocumentNumberField => IsSupplierSide != IsRefund ? "supplierDocumentNo" : "number";

    /// <summary>Türün metni (ör. <c>accounting.receipts.title</c>).</summary>
    public string Text(string name, params object?[] args) => Texts.Get($"{TextPrefix}.{name}", args);
}
