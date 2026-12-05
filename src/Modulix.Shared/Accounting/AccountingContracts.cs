using Modulix.Shared.Records;

namespace Modulix.Shared.Accounting;

/// <summary>
/// Muhasebe modülünün izin, kayıt türü ve lookup anahtarları (arayüz için); sunucudaki <c>AccountingModule</c> ile aynıdır (birim testle
/// denetlenir). Cari ve fatura kayıtları genel kayıt uçlarından (<c>/api/records/accounting.*</c>) okunur ve yazılır; kesim, iptal ve
/// önizleme <c>/api/accounting</c> altındadır.
/// </summary>
public static class AccountingAccess
{
    public const string ModuleKey = "accounting";

    public const string AccountsRead = "accounting.accounts.read";
    public const string AccountsWrite = "accounting.accounts.write";
    public const string SalesInvoicesRead = "accounting.sales-invoices.read";
    public const string SalesInvoicesWrite = "accounting.sales-invoices.write";
    public const string SalesInvoicesIssue = "accounting.sales-invoices.issue";
    public const string SalesInvoicesCancel = "accounting.sales-invoices.cancel";
    public const string PurchaseInvoicesRead = "accounting.purchase-invoices.read";
    public const string PurchaseInvoicesWrite = "accounting.purchase-invoices.write";
    public const string PurchaseInvoicesIssue = "accounting.purchase-invoices.issue";
    public const string PurchaseInvoicesCancel = "accounting.purchase-invoices.cancel";
    public const string ReceiptsRead = "accounting.receipts.read";
    public const string ReceiptsWrite = "accounting.receipts.write";
    public const string ReceiptsCancel = "accounting.receipts.cancel";
    public const string DisbursementsRead = "accounting.disbursements.read";
    public const string DisbursementsWrite = "accounting.disbursements.write";
    public const string DisbursementsCancel = "accounting.disbursements.cancel";

    public const string AccountEntityKey = "accounting.account";
    public const string SalesInvoiceEntityKey = "accounting.sales-invoice";
    public const string PurchaseInvoiceEntityKey = "accounting.purchase-invoice";
    public const string ReceiptEntityKey = "accounting.receipt";
    public const string DisbursementEntityKey = "accounting.disbursement";

    /// <summary>Bölümler (ADR-0062): firma yöneticisi kapatabilir.</summary>
    public const string SalesInvoicesFeature = "accounting.sales-invoices";
    public const string PurchaseInvoicesFeature = "accounting.purchase-invoices";

    public const string AccountPartyLookup = "accounting.account.party";
    public const string SalesInvoiceAccountLookup = "accounting.sales-invoice.account";
    public const string SalesInvoiceOwnerLookup = "accounting.sales-invoice.owner";
    public const string PurchaseInvoiceAccountLookup = "accounting.purchase-invoice.account";
    public const string PurchaseInvoiceOwnerLookup = "accounting.purchase-invoice.owner";
    public const string ReceiptAccountLookup = "accounting.receipt.account";
    public const string ReceiptOwnerLookup = "accounting.receipt.owner";
    public const string DisbursementAccountLookup = "accounting.disbursement.account";
    public const string DisbursementOwnerLookup = "accounting.disbursement.owner";

    /// <summary>KDV oranları (sunucudaki <c>InvoiceRules.TaxRates</c> ile aynı).</summary>
    public static IReadOnlyList<decimal> TaxRates { get; } = [0m, 1m, 10m, 20m];

    /// <summary>Fatura kalemi sınırı (sunucudaki <c>Invoice.MaxLines</c>).</summary>
    public const int MaxLines = 200;
}

/// <summary>Fatura kesme isteği: faturanın okunan sürümü (eşzamanlı değişiklikte 409).</summary>
public sealed record IssueInvoiceRequest(long Version);

/// <summary>Fatura iptal isteği: sürüm ve gerekçe (3–500 karakter).</summary>
public sealed record CancelInvoiceRequest(long Version, string? Reason);

/// <summary>Kesim yanıtı: kesilen fatura ve bilgi amaçlı uyarı (ör. risk limiti aşımı).</summary>
public sealed record IssueInvoiceResponse(RecordResponse Invoice, string? Warning);

/// <summary>Önizleme kalemi (yazmaz).</summary>
public sealed record InvoicePreviewLine(decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent);

public sealed record InvoicePreviewRequest(IReadOnlyList<InvoicePreviewLine> Lines);

public sealed record InvoicePreviewLineDto(decimal Net, decimal Tax, decimal Gross);

/// <summary>Önizleme sonucu: sunucunun hesapladığı kalem ve belge tutarları (kayıtta da aynı hesap kullanılır).</summary>
public sealed record InvoicePreviewDto(IReadOnlyList<InvoicePreviewLineDto> Lines, decimal NetTotal, decimal TaxTotal, decimal GrossTotal);

/// <summary>Tahsilat/ödeme iptali (dilim 2): gerekçe zorunlu; eşlenen faturaların ödenen tutarı geri alınır.</summary>
public sealed record CancelPaymentRequest(long Version, string? Reason);

/// <summary>
/// Cari ekstresi satırı: belge türü (<c>sales-invoice</c>, <c>purchase-invoice</c>, <c>receipt</c>, <c>disbursement</c>), tarih, numara, borç
/// (cari bize borçlanır: satış faturası, ödeme), alacak (tahsilat, alış faturası) ve yürüyen bakiye. Tutarlar carinin para birimindedir.
/// </summary>
public sealed record AccountStatementLineDto(
    string DocumentType, Guid DocumentId, DateOnly Date, string? Number, DateOnly? DueDate, decimal Debit, decimal Credit, decimal Balance);

/// <summary>
/// Cari ekstresi: dönem başı devir, hareketler, dönem toplamları ve dönem sonu bakiye (pozitif: cari bize borçlu). <see cref="ExcludedTypes"/>
/// çağıranın okuyamadığı (izin, kapalı bölüm) belge türleridir; doluysa ekstre kısmidir.
/// </summary>
public sealed record AccountStatementDto(
    Guid AccountId, string? AccountName, string Currency, DateOnly? From, DateOnly? To, decimal OpeningBalance,
    IReadOnlyList<AccountStatementLineDto> Lines, decimal TotalDebit, decimal TotalCredit, decimal ClosingBalance, bool Truncated,
    IReadOnlyList<string> ExcludedTypes);
