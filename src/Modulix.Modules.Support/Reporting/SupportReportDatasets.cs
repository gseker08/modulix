using Modulix.Core.Contracts.Reporting;

namespace Modulix.Modules.Support.Reporting;

/// <summary>
/// Destek modülünün ortak rapor merkezine katkısı (ADR-0054, dilim 4b): destek talepleri veri kümesi ve Destek raporları ekranına bağlantı.
/// Veri kümesi kayıt boru hattından okunur (izin, veri kapsamı ve hassas alan kuralları talep kayıt türünündür). Sorumlunun departmanı,
/// ana departmanı ve ekibi kayıtta saklanmaz; rapor çalışırken ortak motor çözer. SLA ve memnuniyet gibi kurallı metrikler bu veri kümesinden
/// değil, Destek raporları ekranından okunur.
/// </summary>
internal static class SupportReportDatasets
{
    public const string Tickets = "support.tickets";

    // Etiketler Web'deki Destek etiketleriyle (SupportLabels) aynıdır.
    private static readonly IReadOnlyList<DatasetOption> Statuses =
    [
        new("New", "Yeni"), new("Triage", "Sınıflandırmada"), new("Assigned", "Atandı"), new("InProgress", "İşlemde"),
        new("WaitingCustomer", "Müşteriden bilgi bekleniyor"), new("WaitingInternal", "İç ekip bekleniyor"), new("Resolved", "Çözüldü"),
        new("Closed", "Kapandı"), new("Reopened", "Yeniden açıldı"), new("Cancelled", "İptal edildi"), new("Merged", "Birleştirildi"),
    ];

    private static readonly IReadOnlyList<DatasetOption> Priorities =
        [new("Low", "Düşük"), new("Normal", "Normal"), new("High", "Yüksek"), new("Critical", "Kritik")];

    private static readonly IReadOnlyList<DatasetOption> Levels = [new("Low", "Düşük"), new("Medium", "Orta"), new("High", "Yüksek")];

    private static readonly IReadOnlyList<DatasetOption> Channels =
    [
        new("User", "Kullanıcı girişi"), new("Phone", "Telefon"), new("Email", "E-posta"), new("Web", "Web formu"), new("Portal", "Müşteri portalı"), new("Api", "API"),
    ];

    // İş kuyruğunda "açık" sayılan durumlar (TicketStatus.IsOpen: son durumlar dışındakiler; çözüldü müşteri teyidini beklerken açıktır).
    private static readonly string[] OpenStatuses =
        ["New", "Triage", "Assigned", "InProgress", "WaitingCustomer", "WaitingInternal", "Resolved", "Reopened"];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new(
        [TicketDataset()],
        [
            new("support.reports.overview", "Destek raporları", "SLA, yaş, kuyruk ve ekip yükü, memnuniyet ve şikâyet göstergeleri.", "destek/raporlar", SupportModule.Permissions.ReportsRead),
        ]);

    private static DatasetDefinition TicketDataset() => new(
        Tickets, "Destek talepleri", SupportModule.Entities.Ticket, 1,
        [
            new("number", "Talep no", DatasetColumnKind.Text, FilterShow),
            new("subject", "Konu", DatasetColumnKind.Text, FilterShow),
            new("typeKey", "Tür", DatasetColumnKind.Choice, All) { ChoiceList = SupportModule.Lists.TicketType, StoreFilter = "typeKey" },
            new("channel", "Kanal", DatasetColumnKind.Choice, All) { Options = Channels, StoreFilter = "channel" },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = Statuses, StoreFilter = "status" },
            new("priority", "Öncelik", DatasetColumnKind.Choice, All) { Options = Priorities, StoreFilter = "priority" },
            new("impact", "Etki", DatasetColumnKind.Choice, All) { Options = Levels },
            new("urgency", "Aciliyet", DatasetColumnKind.Choice, All) { Options = Levels },
            new("categoryId", "Kategori", DatasetColumnKind.Lookup, All) { LookupKey = SupportLookupDefinitions.TicketCategory, StoreFilter = "categoryId" },
            new("queueId", "Kuyruk", DatasetColumnKind.Lookup, All) { LookupKey = SupportLookupDefinitions.TicketQueue, StoreFilter = "queueId" },
            new("partyId", "Müşteri", DatasetColumnKind.Lookup, All) { LookupKey = SupportLookupDefinitions.TicketParty, StoreFilter = "partyId" },
            new("ownerId", "Sorumlu", DatasetColumnKind.Lookup, All) { LookupKey = SupportLookupDefinitions.TicketOwner, StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("resolutionCode", "Çözüm kodu", DatasetColumnKind.Choice, All) { ChoiceList = SupportModule.Lists.ResolutionCode },
            new("reopenCount", "Yeniden açılma sayısı", DatasetColumnKind.Number, ColumnUse.Measure | FilterShow),
            new("createdAt", "Açılış zamanı", DatasetColumnKind.DateTime, All) { StoreFilterFrom = "createdFrom", StoreFilterTo = "createdTo" },
            new("resolvedAt", "Çözüm zamanı", DatasetColumnKind.DateTime, All),
            new("closedAt", "Kapanış zamanı", DatasetColumnKind.DateTime, All),
            new("firstResponseDueAt", "İlk yanıt hedefi", DatasetColumnKind.DateTime, All),
            new("resolutionDueAt", "Çözüm hedefi", DatasetColumnKind.DateTime, All),
        ])
    {
        DefaultColumns = ["number", "subject", "typeKey", "status", "priority", "ownerId", "createdAt"],
        RecordPath = "destek/talepler/{id}",
        ReadyReports =
        [
            new("support.tickets.open-by-unit", "Departmana göre açık talepler", "Açık taleplerin sorumlunun departmanı bazında adedi (her talep tek departmanda sayılır).",
                new(Tickets, [], [new("status", FilterOperator.In, null, OpenStatuses)], [new("ownerUnit")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("support.tickets.resolved-by-team", "Ekibe göre çözülen talepler", "Çözülen ve kapanan taleplerin sorumlunun birincil ekibi bazında adedi.",
                new(Tickets, [], [new("status", FilterOperator.In, null, ["Resolved", "Closed"])], [new("ownerTeam")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("support.tickets.open-by-priority", "Önceliğe göre açık talepler", "Açık taleplerin öncelik bazında adedi.",
                new(Tickets, [], [new("status", FilterOperator.In, null, OpenStatuses)], [new("priority")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Pie)),
        ],
    };
}
