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

    // Etiketler Web'deki muhasebe etiketleriyle (AccountingLabels) aynıdır.
    private static readonly IReadOnlyList<DatasetOption> Statuses =
        [new("draft", "Taslak"), new("issued", "Kesildi"), new("cancelled", "İptal edildi")];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new(
        [
            InvoiceDataset(SalesInvoices, "Satış faturaları", AccountingModule.Entities.SalesInvoice, AccountingLookupDefinitions.SalesInvoiceAccount,
                AccountingLookupDefinitions.SalesInvoiceOwner, "muhasebe/satis-faturalari/{id}", "satış"),
            InvoiceDataset(PurchaseInvoices, "Alış faturaları", AccountingModule.Entities.PurchaseInvoice, AccountingLookupDefinitions.PurchaseInvoiceAccount,
                AccountingLookupDefinitions.PurchaseInvoiceOwner, "muhasebe/alis-faturalari/{id}", "alış"),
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
}
