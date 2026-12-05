using Modulix.Core.Contracts.Reporting;

namespace Modulix.Modules.Orders.Reporting;

/// <summary>
/// Sipariş modülünün ortak rapor merkezine katkısı (ADR-0054, dilim 4b): siparişler veri kümesi. Veri kümesi kayıt boru hattından okunur
/// (izin, veri kapsamı ve hassas alan kuralları sipariş kayıt türünündür; tutar alanları sipariş tutarları iznine bağlıdır). Satış sorumlusunun
/// departmanı, ana departmanı ve ekibi kayıtta saklanmaz; rapor çalışırken ortak motor çözer. Kaynak teklif alanları bilerek yoktur
/// (teklif bölümü kapatılabilir, ADR-0062).
/// </summary>
internal static class OrdersReportDatasets
{
    public const string Orders = "orders.orders";

    // Etiketler Web'deki sipariş etiketleriyle (OrderLabels) aynıdır.
    private static readonly IReadOnlyList<DatasetOption> Statuses =
    [
        new("Draft", "Taslak"), new("PendingApproval", "Onay bekliyor"), new("Approved", "Onaylandı"), new("Cancelled", "İptal edildi"), new("Closed", "Kapatıldı"),
    ];

    private static readonly IReadOnlyList<DatasetOption> Handovers =
    [
        new("NotStarted", "Devir başlamadı"), new("Preparing", "Devir hazırlanıyor"), new("Ready", "Devre hazır"), new("Sent", "Operasyona gönderildi"),
        new("InfoRequested", "Bilgi bekleniyor"), new("Accepted", "Operasyon kabul etti"),
    ];

    private static readonly IReadOnlyList<DatasetOption> Fulfillments =
        [new("NotStarted", "Başlamadı"), new("Planned", "Planlandı"), new("Partial", "Kısmen gerçekleşti"), new("Completed", "Tamamlandı")];

    private static readonly IReadOnlyList<DatasetOption> ConversionModes = [new("Full", "Tamamı"), new("Partial", "Kısmi")];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new([OrderDataset()], []);

    private static DatasetDefinition OrderDataset() => new(
        Orders, "Siparişler", OrdersModule.Entities.Order, 1,
        [
            new("number", "Sipariş no", DatasetColumnKind.Text, FilterShow),
            new("title", "Başlık", DatasetColumnKind.Text, FilterShow),
            new("ownerId", "Satış sorumlusu", DatasetColumnKind.Lookup, All) { LookupKey = OrdersLookupDefinitions.OrderOwner, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = Statuses, StoreFilter = "status" },
            new("handoverStatus", "Devir durumu", DatasetColumnKind.Choice, All) { Options = Handovers, StoreFilter = "handoverStatus" },
            new("fulfillmentStatus", "Gerçekleşme", DatasetColumnKind.Choice, All) { Options = Fulfillments, StoreFilter = "fulfillmentStatus" },
            new("conversionMode", "Dönüşüm kipi", DatasetColumnKind.Choice, All) { Options = ConversionModes },
            new("currency", "Para birimi", DatasetColumnKind.Text, All) { StoreFilter = "currency" },
            new("netTotal", "Net toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("grossTotal", "Genel toplam", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("acceptedAt", "Kabul zamanı", DatasetColumnKind.DateTime, All),
            new("plannedStartDate", "Planlanan başlangıç", DatasetColumnKind.Date, All),
            new("plannedDeliveryDate", "Planlanan teslim", DatasetColumnKind.Date, All) { StoreFilterFrom = "deliveryFrom", StoreFilterTo = "deliveryTo" },
        ])
    {
        DefaultColumns = ["number", "title", "ownerId", "status", "grossTotal", "plannedDeliveryDate"],
        RecordPath = "siparisler/{id}",
        ReadyReports =
        [
            new("orders.orders.by-unit", "Departmana göre siparişler", "Siparişlerin satış sorumlusunun departmanı bazında adedi ve genel toplamı (her sipariş tek departmanda sayılır).",
                new(Orders, [], [], [new("ownerUnit")], [new(null, Aggregation.Count), new("grossTotal", Aggregation.Sum)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("orders.orders.by-team", "Ekibe göre siparişler", "Siparişlerin satış sorumlusunun birincil ekibi bazında adedi.",
                new(Orders, [], [], [new("ownerTeam")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("orders.orders.accepted-monthly", "Aylık kabul edilen siparişler", "Müşteri kabul zamanına göre siparişlerin aylık adedi.",
                new(Orders, [], [], [new("acceptedAt", DateGrain.Month)], [new(null, Aggregation.Count)],
                    new("acceptedAt"), ChartKind.Line)),
        ],
    };
}
