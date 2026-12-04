using Modulix.Core.Contracts.Reporting;

namespace Modulix.Modules.Contracts.Reporting;

/// <summary>
/// Sözleşme modülünün ortak rapor merkezine katkısı (ADR-0054, dilim 4b): sözleşmeler veri kümesi. Veri kümesi kayıt boru hattından okunur
/// (izin, veri kapsamı ve hassas alan kuralları sözleşme kayıt türünündür); bedel ve toplam sütunları <c>contracts.financials.read</c> izni
/// olmayan için hiç görünmez. Tutarlar para birimine göre ayrı toplanır. Sorumlunun departmanı, ana departmanı ve ekibi kayıtta saklanmaz;
/// rapor çalışırken ortak motor çözer.
/// </summary>
internal static class ContractsReportDatasets
{
    public const string Contracts = "contracts.contracts";

    // Etiketler Web'deki Sözleşme etiketleriyle (ContractLabels) aynıdır.
    private static readonly IReadOnlyList<DatasetOption> Preparations =
        [new("Draft", "Taslak"), new("InReview", "İncelemede"), new("ReadyToPublish", "Yayıma hazır")];

    private static readonly IReadOnlyList<DatasetOption> Approvals =
    [
        new("NotRequired", "Onay gerekmiyor"), new("Pending", "Onay bekliyor"), new("Approved", "Onaylandı"), new("Rejected", "Onay reddedildi"),
        new("Withdrawn", "Onay geri çekildi"),
    ];

    private static readonly IReadOnlyList<DatasetOption> Signatures =
    [
        new("NotSent", "İmzaya gönderilmedi"), new("Pending", "İmza bekliyor"), new("PartiallySigned", "Kısmen imzalandı"), new("Completed", "İmzalandı"),
        new("Rejected", "İmza reddedildi"), new("Expired", "İmza süresi doldu"), new("Cancelled", "İmza iptal edildi"),
    ];

    private static readonly IReadOnlyList<DatasetOption> Effectives =
    [
        new("NotInForce", "Yürürlükte değil"), new("AwaitingStart", "Başlangıcı bekleniyor"), new("Active", "Aktif"), new("Suspended", "Askıda"),
        new("Expired", "Süresi doldu"), new("Terminated", "Feshedildi"), new("Cancelled", "İptal edildi"),
    ];

    private static readonly IReadOnlyList<DatasetOption> RenewalModes =
        [new("None", "Yenilemesiz"), new("Manual", "Manuel yenileme"), new("Automatic", "Otomatik yenileme")];

    private static readonly IReadOnlyList<DatasetOption> Confidentialities =
        [new("Internal", "Kurum içi"), new("Confidential", "Gizli"), new("Restricted", "Kısıtlı")];

    private static readonly IReadOnlyList<DatasetOption> RiskLevels = [new("Low", "Düşük"), new("Medium", "Orta"), new("High", "Yüksek")];

    // Yürürlükte sayılan durumlar (EffectiveStatus.IsBinding): başlangıcı beklenen, aktif ve askıda.
    private static readonly string[] BindingStatuses = ["AwaitingStart", "Active", "Suspended"];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new([ContractDataset()], []);

    private static DatasetDefinition ContractDataset() => new(
        Contracts, "Sözleşmeler", ContractsModule.Entities.Contract, 1,
        [
            new("number", "Sözleşme no", DatasetColumnKind.Text, FilterShow),
            new("title", "Başlık", DatasetColumnKind.Text, FilterShow),
            new("type", "Tür", DatasetColumnKind.Choice, All) { ChoiceList = ContractsModule.Lists.ContractType, StoreFilter = "type" },
            new("partyId", "Müşteri", DatasetColumnKind.Lookup, All) { LookupKey = ContractsLookupDefinitions.ContractParty, StoreFilter = "partyId" },
            new("ownerId", "Sorumlu", DatasetColumnKind.Lookup, All) { LookupKey = ContractsLookupDefinitions.ContractOwner, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("preparationStatus", "Hazırlık durumu", DatasetColumnKind.Choice, All) { Options = Preparations, StoreFilter = "preparationStatus" },
            new("approvalStatus", "Onay durumu", DatasetColumnKind.Choice, All) { Options = Approvals, StoreFilter = "approvalStatus" },
            new("signatureStatus", "İmza durumu", DatasetColumnKind.Choice, All) { Options = Signatures, StoreFilter = "signatureStatus" },
            new("effectiveStatus", "Yürürlük durumu", DatasetColumnKind.Choice, All) { Options = Effectives, StoreFilter = "effectiveStatus" },
            new("renewalMode", "Yenileme yöntemi", DatasetColumnKind.Choice, All) { Options = RenewalModes, StoreFilter = "renewalMode" },
            new("riskLevel", "Risk düzeyi", DatasetColumnKind.Choice, All) { Options = RiskLevels },
            new("confidentiality", "Gizlilik", DatasetColumnKind.Choice, All) { Options = Confidentialities, StoreFilter = "confidentiality" },
            new("currency", "Para birimi", DatasetColumnKind.Text, All) { StoreFilter = "currency" },
            new("contractValue", "Sözleşme bedeli", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("grossTotal", "Genel toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("startDate", "Başlangıç", DatasetColumnKind.Date, All) { StoreFilterFrom = "startFrom", StoreFilterTo = "startTo" },
            new("endDate", "Bitiş", DatasetColumnKind.Date, All) { StoreFilterFrom = "endFrom", StoreFilterTo = "endTo" },
            new("noticeDeadline", "Son bildirim tarihi", DatasetColumnKind.Date, All) { StoreFilterFrom = "noticeFrom", StoreFilterTo = "noticeTo" },
            new("isIndefinite", "Belirsiz süreli", DatasetColumnKind.Flag, All) { StoreFilter = "indefinite" },
        ])
    {
        AllowsCustomFields = true,
        DefaultColumns = ["number", "title", "type", "partyId", "ownerId", "effectiveStatus", "endDate", "contractValue"],
        RecordPath = "sozlesmeler/{id}",
        ReadyReports =
        [
            new("contracts.contracts.active-by-unit", "Departmana göre yürürlükteki sözleşmeler", "Yürürlükteki sözleşmelerin sorumlunun departmanı bazında adedi ve bedeli (para birimine göre ayrı).",
                new(Contracts, [], [new("effectiveStatus", FilterOperator.In, null, BindingStatuses)], [new("ownerUnit")],
                    [new(null, Aggregation.Count), new("contractValue", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
            new("contracts.contracts.active-by-team", "Ekibe göre yürürlükteki sözleşmeler", "Yürürlükteki sözleşmelerin sorumlunun birincil ekibi bazında adedi ve bedeli (para birimine göre ayrı).",
                new(Contracts, [], [new("effectiveStatus", FilterOperator.In, null, BindingStatuses)], [new("ownerTeam")],
                    [new(null, Aggregation.Count), new("contractValue", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
            new("contracts.contracts.ending-by-month", "Aylık bitiş tarihi", "Yürürlükteki sözleşmelerin bitiş ayına göre adedi.",
                new(Contracts, [], [new("effectiveStatus", FilterOperator.In, null, BindingStatuses)], [new("endDate", DateGrain.Month)],
                    [new(null, Aggregation.Count)], new("endDate"), ChartKind.Line)),
        ],
    };
}
