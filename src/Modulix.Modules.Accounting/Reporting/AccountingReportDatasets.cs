using Modulix.Core.Contracts.Reporting;

namespace Modulix.Modules.Accounting.Reporting;

/// <summary>
/// Muhasebe modülünün ortak rapor merkezine katkısı (ADR-0054): satış ve alış faturaları veri kümeleri. Veri kümesi kayıt boru hattından
/// okunur (izin, şirket ve veri kapsamı, bölüm ve hassas alan kuralları fatura kayıt türünündür). Sorumlunun departmanı, ana departmanı ve
/// ekibi kayıtta saklanmaz; rapor çalışırken ortak motor çözer. Tutarlar faturanın kendi para birimindedir.
/// </summary>
internal static class AccountingReportDatasets
{
    public const string SalesInvoices = "accounting.sales-invoices";
    public const string PurchaseInvoices = "accounting.purchase-invoices";
    public const string SalesReturns = "accounting.sales-returns";
    public const string PurchaseReturns = "accounting.purchase-returns";
    public const string Receipts = "accounting.receipts";
    public const string Disbursements = "accounting.disbursements";
    public const string SalesRefunds = "accounting.sales-refunds";
    public const string PurchaseRefunds = "accounting.purchase-refunds";

    // Etiketler Web'deki muhasebe etiketleriyle (AccountingLabels) aynıdır.
    private static readonly IReadOnlyList<DatasetOption> Statuses =
        [new("draft", "Taslak"), new("issued", "Kesildi"), new("cancelled", "İptal edildi")];

    private static readonly IReadOnlyList<DatasetOption> PaymentStatuses =
        [new("unpaid", "Ödenmedi"), new("partial", "Kısmi ödendi"), new("paid", "Ödendi")];

    private static readonly IReadOnlyList<DatasetOption> RecordStatuses =
        [new("recorded", "Kaydedildi"), new("cancelled", "İptal edildi")];

    private static readonly IReadOnlyList<DatasetOption> Methods =
        [new("cash", "Nakit"), new("bank", "Banka havalesi/EFT"), new("card", "Kredi kartı"), new("check", "Çek"), new("other", "Diğer")];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new(
        [
            InvoiceDataset(SalesInvoices, "Satış faturaları", AccountingModule.Entities.SalesInvoice, AccountingLookupDefinitions.SalesInvoiceAccount,
                AccountingLookupDefinitions.SalesInvoiceOwner, "muhasebe/satis-faturalari/{id}", "satış"),
            InvoiceDataset(PurchaseInvoices, "Alış faturaları", AccountingModule.Entities.PurchaseInvoice, AccountingLookupDefinitions.PurchaseInvoiceAccount,
                AccountingLookupDefinitions.PurchaseInvoiceOwner, "muhasebe/alis-faturalari/{id}", "alış"),
            ReturnDataset(SalesReturns, "Satıştan iadeler", AccountingModule.Entities.SalesReturn, AccountingLookupDefinitions.SalesReturnAccount,
                AccountingLookupDefinitions.SalesReturnOwner, "muhasebe/satis-iadeleri/{id}", "satıştan iade", "supplierDocumentNo", "Müşteri belge no"),
            ReturnDataset(PurchaseReturns, "Alıştan iadeler", AccountingModule.Entities.PurchaseReturn, AccountingLookupDefinitions.PurchaseReturnAccount,
                AccountingLookupDefinitions.PurchaseReturnOwner, "muhasebe/alis-iadeleri/{id}", "alıştan iade", "number", "İade no"),
            PaymentDataset(Receipts, "Tahsilatlar", AccountingModule.Entities.Receipt, AccountingLookupDefinitions.ReceiptAccount,
                AccountingLookupDefinitions.ReceiptOwner, "muhasebe/tahsilatlar/{id}", "tahsilat"),
            PaymentDataset(Disbursements, "Ödemeler", AccountingModule.Entities.Disbursement, AccountingLookupDefinitions.DisbursementAccount,
                AccountingLookupDefinitions.DisbursementOwner, "muhasebe/odemeler/{id}", "ödeme"),
            PaymentDataset(SalesRefunds, "Müşteriye para iadeleri", AccountingModule.Entities.SalesRefund, AccountingLookupDefinitions.SalesRefundAccount,
                AccountingLookupDefinitions.SalesRefundOwner, "muhasebe/satis-para-iadeleri/{id}", "müşteriye para iadesi"),
            PaymentDataset(PurchaseRefunds, "Tedarikçiden para iadeleri", AccountingModule.Entities.PurchaseRefund, AccountingLookupDefinitions.PurchaseRefundAccount,
                AccountingLookupDefinitions.PurchaseRefundOwner, "muhasebe/alis-para-iadeleri/{id}", "tedarikçiden para iadesi"),
        ],
        []);

    private static DatasetDefinition InvoiceDataset(
        string key, string name, string entityKey, string accountLookup, string ownerLookup, string recordPath, string kindLabel) => new(
        key, name, entityKey, 1,
        [
            new("number", "Fatura no", DatasetColumnKind.Text, FilterShow),
            new("accountId", "Cari hesap", DatasetColumnKind.Lookup, All) { LookupKey = accountLookup, StoreFilter = "accountId" },
            new("ownerId", "Sorumlu", DatasetColumnKind.Lookup, All) { LookupKey = ownerLookup, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = Statuses, StoreFilter = "status" },
            new("currency", "Para birimi", DatasetColumnKind.Text, All) { StoreFilter = "currency" },
            new("netTotal", "Ara toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("taxTotal", "KDV", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("grossTotal", "Genel toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("paidAmount", "Ödenen tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("returnedAmount", "İade edilen tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("openAmount", "Açık tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("paymentStatus", "Ödeme durumu", DatasetColumnKind.Choice, All) { Options = PaymentStatuses, StoreFilter = "paymentStatus" },
            new("invoiceDate", "Fatura tarihi", DatasetColumnKind.Date, All) { StoreFilterFrom = "dateFrom", StoreFilterTo = "dateTo" },
            new("dueDate", "Vade tarihi", DatasetColumnKind.Date, All),
        ])
    {
        DefaultColumns = ["number", "accountId", "ownerId", "status", "grossTotal", "invoiceDate"],
        RecordPath = recordPath,
        ReadyReports =
        [
            new($"{key}.by-unit", $"Departmana göre {kindLabel} faturaları",
                $"Kesilmiş {kindLabel} faturalarının sorumlunun departmanı bazında adedi ve genel toplamı (her fatura tek departmanda sayılır).",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "issued")], [new("ownerUnit")],
                    [new(null, Aggregation.Count), new("grossTotal", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
            new($"{key}.by-team", $"Ekibe göre {kindLabel} faturaları", $"Kesilmiş {kindLabel} faturalarının sorumlunun birincil ekibi bazında adedi.",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "issued")], [new("ownerTeam")],
                    [new(null, Aggregation.Count)], new("count", SortDirection.Descending), ChartKind.Bar)),
            new($"{key}.monthly", $"Aylık {kindLabel} faturaları", $"Fatura tarihine göre kesilmiş {kindLabel} faturalarının aylık genel toplamı.",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "issued")], [new("invoiceDate", DateGrain.Month)],
                    [new("grossTotal", Aggregation.Sum)], new("invoiceDate"), ChartKind.Line)),
        ],
    };

    // İade (dilim 4): ödeme alanları yoktur; belge numarası satıştan iadede müşterinin, alıştan iadede bizim numaramızdır.
    private static DatasetDefinition ReturnDataset(
        string key, string name, string entityKey, string accountLookup, string ownerLookup, string recordPath, string kindLabel,
        string documentColumn, string documentLabel) => new(
        key, name, entityKey, 1,
        [
            new(documentColumn, documentLabel, DatasetColumnKind.Text, FilterShow),
            new("originalInvoiceNumber", "Asıl fatura no", DatasetColumnKind.Text, FilterShow),
            new("accountId", "Cari hesap", DatasetColumnKind.Lookup, All) { LookupKey = accountLookup, StoreFilter = "accountId" },
            new("ownerId", "Sorumlu", DatasetColumnKind.Lookup, All) { LookupKey = ownerLookup, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = Statuses, StoreFilter = "status" },
            new("currency", "Para birimi", DatasetColumnKind.Text, All) { StoreFilter = "currency" },
            new("netTotal", "Ara toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("taxTotal", "KDV", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("grossTotal", "Genel toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("invoiceDate", "İade tarihi", DatasetColumnKind.Date, All) { StoreFilterFrom = "dateFrom", StoreFilterTo = "dateTo" },
        ])
    {
        DefaultColumns = [documentColumn, "originalInvoiceNumber", "accountId", "ownerId", "status", "grossTotal", "invoiceDate"],
        RecordPath = recordPath,
        ReadyReports =
        [
            new($"{key}.by-unit", $"Departmana göre {kindLabel} faturaları",
                $"Kesilmiş {kindLabel} faturalarının sorumlunun departmanı bazında adedi ve genel toplamı (her fatura tek departmanda sayılır).",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "issued")], [new("ownerUnit")],
                    [new(null, Aggregation.Count), new("grossTotal", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
            new($"{key}.monthly", $"Aylık {kindLabel} faturaları", $"İade tarihine göre kesilmiş {kindLabel} faturalarının aylık genel toplamı.",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "issued")], [new("invoiceDate", DateGrain.Month)],
                    [new("grossTotal", Aggregation.Sum)], new("invoiceDate"), ChartKind.Line)),
        ],
    };

    private static DatasetDefinition PaymentDataset(
        string key, string name, string entityKey, string accountLookup, string ownerLookup, string recordPath, string kindLabel) => new(
        key, name, entityKey, 1,
        [
            new("number", "Makbuz no", DatasetColumnKind.Text, FilterShow),
            new("accountId", "Cari hesap", DatasetColumnKind.Lookup, All) { LookupKey = accountLookup, StoreFilter = "accountId" },
            new("ownerId", "Sorumlu", DatasetColumnKind.Lookup, All) { LookupKey = ownerLookup, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = RecordStatuses, StoreFilter = "status" },
            new("method", "Ödeme yöntemi", DatasetColumnKind.Choice, All) { Options = Methods, StoreFilter = "method" },
            new("currency", "Para birimi", DatasetColumnKind.Text, All),
            new("amount", "Tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("allocatedAmount", "Eşlenen tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("unallocatedAmount", "Eşlenmeyen tutar (avans)", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("paymentDate", "Tarih", DatasetColumnKind.Date, All) { StoreFilterFrom = "dateFrom", StoreFilterTo = "dateTo" },
        ])
    {
        DefaultColumns = ["number", "accountId", "ownerId", "method", "amount", "paymentDate"],
        RecordPath = recordPath,
        ReadyReports =
        [
            new($"{key}.monthly", $"Aylık {kindLabel} toplamı", $"Tarihe göre kayıtlı {kindLabel} kayıtlarının aylık toplamı.",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "recorded")], [new("paymentDate", DateGrain.Month)],
                    [new("amount", Aggregation.Sum)], new("paymentDate"), ChartKind.Line)),
            new($"{key}.by-method", $"Yönteme göre {kindLabel}", $"Kayıtlı {kindLabel} kayıtlarının ödeme yöntemine göre adedi ve toplamı.",
                new(key, [], [new ReportFilter("status", FilterOperator.Equals, "recorded")], [new("method")],
                    [new(null, Aggregation.Count), new("amount", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
        ],
    };
}
