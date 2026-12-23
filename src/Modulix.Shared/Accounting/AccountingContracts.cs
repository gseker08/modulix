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
    public const string SalesReturnsRead = "accounting.sales-returns.read";
    public const string SalesReturnsWrite = "accounting.sales-returns.write";
    public const string SalesReturnsIssue = "accounting.sales-returns.issue";
    public const string SalesReturnsCancel = "accounting.sales-returns.cancel";
    public const string PurchaseReturnsRead = "accounting.purchase-returns.read";
    public const string PurchaseReturnsWrite = "accounting.purchase-returns.write";
    public const string PurchaseReturnsIssue = "accounting.purchase-returns.issue";
    public const string PurchaseReturnsCancel = "accounting.purchase-returns.cancel";
    public const string ReceiptsRead = "accounting.receipts.read";
    public const string ReceiptsWrite = "accounting.receipts.write";
    public const string ReceiptsCancel = "accounting.receipts.cancel";
    public const string DisbursementsRead = "accounting.disbursements.read";
    public const string DisbursementsWrite = "accounting.disbursements.write";
    public const string DisbursementsCancel = "accounting.disbursements.cancel";
    public const string SalesRefundsRead = "accounting.sales-refunds.read";
    public const string SalesRefundsWrite = "accounting.sales-refunds.write";
    public const string SalesRefundsCancel = "accounting.sales-refunds.cancel";
    public const string PurchaseRefundsRead = "accounting.purchase-refunds.read";
    public const string PurchaseRefundsWrite = "accounting.purchase-refunds.write";
    public const string PurchaseRefundsCancel = "accounting.purchase-refunds.cancel";
    public const string LedgerRead = "accounting.ledger.read";
    public const string LedgerWrite = "accounting.ledger.write";
    public const string JournalRead = "accounting.journal.read";
    public const string JournalWrite = "accounting.journal.write";
    public const string JournalPost = "accounting.journal.post";
    public const string JournalReverse = "accounting.journal.reverse";
    public const string EDocumentsRead = "accounting.edocuments.read";
    public const string EDocumentsSend = "accounting.edocuments.send";
    public const string EDocumentsCancel = "accounting.edocuments.cancel";
    public const string EDocumentsSettings = "accounting.edocuments.settings";

    public const string AccountEntityKey = "accounting.account";
    public const string SalesInvoiceEntityKey = "accounting.sales-invoice";
    public const string PurchaseInvoiceEntityKey = "accounting.purchase-invoice";
    public const string SalesReturnEntityKey = "accounting.sales-return";
    public const string PurchaseReturnEntityKey = "accounting.purchase-return";
    public const string ReceiptEntityKey = "accounting.receipt";
    public const string DisbursementEntityKey = "accounting.disbursement";
    public const string SalesRefundEntityKey = "accounting.sales-refund";
    public const string PurchaseRefundEntityKey = "accounting.purchase-refund";
    public const string LedgerAccountEntityKey = "accounting.ledger-account";
    public const string JournalEntryEntityKey = "accounting.journal-entry";
    public const string EDocumentEntityKey = "accounting.e-document";
    public const string EDocumentProfileEntityKey = "accounting.e-document-profile";

    /// <summary>Bölümler (ADR-0062): firma yöneticisi kapatabilir.</summary>
    public const string SalesInvoicesFeature = "accounting.sales-invoices";
    public const string PurchaseInvoicesFeature = "accounting.purchase-invoices";
    public const string SalesReturnsFeature = "accounting.sales-returns";
    public const string PurchaseReturnsFeature = "accounting.purchase-returns";
    public const string GeneralLedgerFeature = "accounting.general-ledger";
    public const string EDocumentsFeature = "accounting.e-documents";

    public const string AccountPartyLookup = "accounting.account.party";
    public const string SalesInvoiceAccountLookup = "accounting.sales-invoice.account";
    public const string SalesInvoiceOwnerLookup = "accounting.sales-invoice.owner";
    public const string PurchaseInvoiceAccountLookup = "accounting.purchase-invoice.account";
    public const string PurchaseInvoiceOwnerLookup = "accounting.purchase-invoice.owner";
    public const string SalesReturnAccountLookup = "accounting.sales-return.account";
    public const string SalesReturnOwnerLookup = "accounting.sales-return.owner";
    public const string PurchaseReturnAccountLookup = "accounting.purchase-return.account";
    public const string PurchaseReturnOwnerLookup = "accounting.purchase-return.owner";
    public const string ReceiptAccountLookup = "accounting.receipt.account";
    public const string ReceiptOwnerLookup = "accounting.receipt.owner";
    public const string DisbursementAccountLookup = "accounting.disbursement.account";
    public const string DisbursementOwnerLookup = "accounting.disbursement.owner";
    public const string SalesRefundAccountLookup = "accounting.sales-refund.account";
    public const string SalesRefundOwnerLookup = "accounting.sales-refund.owner";
    public const string PurchaseRefundAccountLookup = "accounting.purchase-refund.account";
    public const string PurchaseRefundOwnerLookup = "accounting.purchase-refund.owner";

    /// <summary>KDV oranları (sunucudaki <c>InvoiceRules.TaxRates</c> ile aynı).</summary>
    public static IReadOnlyList<decimal> TaxRates { get; } = [0m, 1m, 10m, 20m];

    /// <summary>Fatura kalemi sınırı (sunucudaki <c>Invoice.MaxLines</c>).</summary>
    public const int MaxLines = 200;

    /// <summary>Yevmiye fişi satır sınırı (sunucudaki <c>JournalEntry.MaxLines</c>).</summary>
    public const int MaxJournalLines = 200;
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

/// <summary>
/// İade edilebilir kalem (dilim 4): asıl faturanın bir kalemi, bu kaleme karşı kesilmiş iadelerin toplam miktarı ve kalan miktar. Fiyat, iskonto ve
/// KDV asıl kalemdendir; iade yalnızca miktarı seçer.
/// </summary>
public sealed record ReturnableLineDto(
    Guid LineId, int Position, string Name, string? UnitName, decimal Quantity, decimal ReturnedQuantity, decimal RemainingQuantity,
    decimal UnitPrice, decimal DiscountPercent, decimal TaxRatePercent);

/// <summary>Asıl faturanın iade edilebilir kalemleri (yazmaz): fatura kesilmiş değilse ya da iade edilecek bir şey kalmadıysa <c>CanReturn</c> false.</summary>
public sealed record ReturnableLinesDto(Guid InvoiceId, string Currency, bool CanReturn, IReadOnlyList<ReturnableLineDto> Lines);

/// <summary>Tahsilat/ödeme ve para iadesi iptali (dilim 2): gerekçe zorunlu; eşlenen belgelerin ödenen tutarı geri alınır.</summary>
public sealed record CancelPaymentRequest(long Version, string? Reason);

/// <summary>
/// Cari ekstresi satırı: belge türü (<c>sales-invoice</c>, <c>purchase-invoice</c>, <c>sales-return</c>, <c>purchase-return</c>, <c>receipt</c>, <c>disbursement</c>, <c>sales-refund</c>, <c>purchase-refund</c>), tarih, numara, borç
/// (cari bize borçlanır: satış faturası, ödeme, müşteriye para iadesi), alacak (tahsilat, alış faturası, tedarikçiden para iadesi) ve yürüyen bakiye. Tutarlar carinin para birimindedir.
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

/// <summary>Yevmiye fişini kesinleştirme isteği (dilim 3): fişin okunan sürümü.</summary>
public sealed record PostJournalRequest(long Version);

/// <summary>Ters kayıt isteği: sürüm ve gerekçe (3–500 karakter).</summary>
public sealed record ReverseJournalRequest(long Version, string? Reason);

/// <summary>Tekdüzen şablonu yükleme isteği: şirket (boşsa aktif şirket).</summary>
public sealed record LoadLedgerTemplateRequest(Guid? CompanyId);

/// <summary>Şablon yükleme sonucu: eklenen ve zaten var olduğu için atlanan hesap sayısı.</summary>
public sealed record LoadLedgerTemplateResponse(int Added, int Skipped);

/// <summary>
/// Mizan satırı: hesap, dönem başı bakiye (borç − alacak), dönem borç ve alacak toplamı, dönem sonu bakiye. Tutarlar TRY'dir; yalnızca
/// kesinleşmiş fişler (ters kaydı alınanlar ve ters kayıtlar dahil, birbirini sıfırlar) sayılır.
/// </summary>
public sealed record TrialBalanceRowDto(
    Guid LedgerAccountId, string Code, string Name, decimal OpeningBalance, decimal PeriodDebit, decimal PeriodCredit, decimal ClosingBalance);

/// <summary>Mizan (dilim 3): şirket ve dönem; dönem borç ve alacak toplamı eşittir.</summary>
public sealed record TrialBalanceDto(
    Guid CompanyId, DateOnly? From, DateOnly? To, IReadOnlyList<TrialBalanceRowDto> Rows, decimal TotalDebit, decimal TotalCredit);
