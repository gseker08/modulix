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

    /// <summary>Satış ve alış faturasının adres ve anahtarları.</summary>
    public static InvoiceKind KindOf(bool purchase) => purchase ? InvoiceKind.Purchase : InvoiceKind.Sales;
}

/// <summary>Fatura türünün arayüz bilgileri: kayıt türü, adres, izinler ve metin anahtarları.</summary>
public sealed record InvoiceKind(
    bool IsPurchase, string EntityKey, string Route, string ActionSegment, string Read, string Write, string Issue, string Cancel,
    string AccountLookup, string OwnerLookup, string FeatureKey, string TextPrefix)
{
    public static InvoiceKind Sales { get; } = new(
        false, AccountingAccess.SalesInvoiceEntityKey, "muhasebe/satis-faturalari", "sales-invoices", AccountingAccess.SalesInvoicesRead,
        AccountingAccess.SalesInvoicesWrite, AccountingAccess.SalesInvoicesIssue, AccountingAccess.SalesInvoicesCancel,
        AccountingAccess.SalesInvoiceAccountLookup, AccountingAccess.SalesInvoiceOwnerLookup, AccountingAccess.SalesInvoicesFeature, "accounting.sales");

    public static InvoiceKind Purchase { get; } = new(
        true, AccountingAccess.PurchaseInvoiceEntityKey, "muhasebe/alis-faturalari", "purchase-invoices", AccountingAccess.PurchaseInvoicesRead,
        AccountingAccess.PurchaseInvoicesWrite, AccountingAccess.PurchaseInvoicesIssue, AccountingAccess.PurchaseInvoicesCancel,
        AccountingAccess.PurchaseInvoiceAccountLookup, AccountingAccess.PurchaseInvoiceOwnerLookup, AccountingAccess.PurchaseInvoicesFeature, "accounting.purchase");

    /// <summary>Türün metni (ör. <c>accounting.sales.title</c>).</summary>
    public string Text(string name, params object?[] args) => Texts.Get($"{TextPrefix}.{name}", args);
}
