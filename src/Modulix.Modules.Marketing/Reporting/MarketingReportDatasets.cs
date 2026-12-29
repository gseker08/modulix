using Modulix.Core.Contracts.Reporting;

namespace Modulix.Modules.Marketing.Reporting;

/// <summary>
/// Pazarlama modülünün ortak rapor merkezine katkısı (ADR-0054, dilim 4b): kampanyalar ve kampanya etkinlikleri veri kümeleri. Veri kümesi kayıt boru hattından okunur
/// (izin, veri kapsamı ve hassas alan kuralları kampanya kayıt türünündür). Sorumlunun departmanı, ana departmanı ve ekibi kayıtta saklanmaz;
/// rapor çalışırken ortak motor çözer. Gönderim ve yanıt göstergeleri bu veri kümesinden değil, kampanya raporundan okunur.
/// </summary>
internal static class MarketingReportDatasets
{
    public const string Campaigns = "marketing.campaigns";
    public const string CampaignActivities = "marketing.campaign-activities";

    private static readonly IReadOnlyList<DatasetOption> Statuses =
        [new("Proposed", "Önerildi"), new("ReadyToLaunch", "Başlatmaya hazır"), new("Launched", "Başlatıldı"), new("Completed", "Tamamlandı"), new("Cancelled", "İptal"), new("Suspended", "Askıda"), new("Archived", "Arşiv")];

    private static readonly IReadOnlyList<DatasetOption> Types =
        [new("Advertisement", "Reklam"), new("DirectMarketing", "Doğrudan pazarlama"), new("Event", "Etkinlik"), new("CoBranding", "Ortak marka"), new("Other", "Diğer")];

    private static readonly IReadOnlyList<DatasetOption> Channels =
        [new("Email", "E-posta"), new("Phone", "Telefon"), new("Sms", "SMS"), new("WhatsApp", "WhatsApp")];

    private static readonly IReadOnlyList<DatasetOption> Targets = [new("Company", "Firma"), new("Person", "Kişi"), new("Lead", "Müşteri adayı")];

    private static readonly IReadOnlyList<DatasetOption> ActivityStatuses =
        [new("Proposed", "Önerildi"), new("Pending", "Bekliyor"), new("InProgress", "Sürüyor"), new("Done", "Tamamlandı"), new("Cancelled", "İptal")];

    private static readonly IReadOnlyList<DatasetOption> ActivityChannels =
        [new("Phone", "Telefon"), new("Appointment", "Randevu"), new("Letter", "Mektup"), new("Email", "E-posta"), new("Other", "Diğer")];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new([CampaignDataset(), CampaignActivityDataset()], []);

    // Etkinlik tutarlarının kendi para birimi yoktur; bu yüzden toplanmaz, yalnız süzülür ve gösterilir (financials.read kayıt kuralıdır).
    private static DatasetDefinition CampaignActivityDataset() => new(
        CampaignActivities, "Kampanya etkinlikleri", MarketingModule.Entities.CampaignActivity, 1,
        [
            new("subject", "Konu", DatasetColumnKind.Text, FilterShow),
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = ActivityStatuses, StoreFilter = "status" },
            new("channel", "Kanal", DatasetColumnKind.Choice, All) { Options = ActivityChannels, StoreFilter = "channel" },
            new("ownerId", "Sorumlu", DatasetColumnKind.User, All) { StoreFilter = "ownerId" },
            new("plannedStart", "Planlanan başlangıç", DatasetColumnKind.DateTime, All),
            new("budget", "Bütçe", DatasetColumnKind.Number, FilterShow),
            new("actualCost", "Gerçekleşen maliyet", DatasetColumnKind.Number, FilterShow),
        ])
    {
        DefaultColumns = ["subject", "status", "channel", "ownerId", "plannedStart"],
    };

    private static DatasetDefinition CampaignDataset() => new(
        Campaigns, "Kampanyalar", MarketingModule.Entities.Campaign, 1,
        [
            new("code", "Kod", DatasetColumnKind.Text, FilterShow),
            new("name", "Ad", DatasetColumnKind.Text, FilterShow),
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = Statuses, StoreFilter = "status" },
            new("type", "Kampanya türü", DatasetColumnKind.Choice, All) { Options = Types, StoreFilter = "type" },
            new("channel", "Kanal", DatasetColumnKind.Choice, All) { Options = Channels, StoreFilter = "channel" },
            new("target", "Hedef", DatasetColumnKind.Choice, All) { Options = Targets, StoreFilter = "target" },
            new("ownerId", "Sorumlu", DatasetColumnKind.User, All) { StoreFilter = "ownerId" },
            new("ownerUnit", "Sorumlunun departmanı", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId" },
            new("ownerTopUnit", "Sorumlunun ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "ownerId", RollUpToDepth = 1 },
            new("ownerTeam", "Sorumlunun ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "ownerId" },
            new("startsOn", "Başlangıç", DatasetColumnKind.Date, All),
            new("endsOn", "Bitiş", DatasetColumnKind.Date, All),
            new("costCurrency", "Maliyet para birimi", DatasetColumnKind.Text, All),
            new("budget", "Bütçe", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "costCurrency" },
            new("actualCost", "Toplam maliyet", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "costCurrency" },
            new("miscCost", "Çeşitli maliyet", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "costCurrency" },
        ])
    {
        DefaultColumns = ["code", "name", "status", "channel", "ownerId", "startsOn", "budget"],
        RecordPath = "pazarlama/kampanyalar/{id}",
        ReadyReports =
        [
            new("marketing.campaigns.budget-by-unit", "Departmana göre kampanya bütçesi", "Kampanyaların sorumlunun departmanı bazında adedi ve bütçe toplamı (her kampanya tek departmanda sayılır).",
                new(Campaigns, [], [], [new("ownerUnit")], [new(null, Aggregation.Count), new("budget", Aggregation.Sum)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("marketing.campaigns.by-team", "Ekibe göre kampanyalar", "Kampanyaların sorumlunun birincil ekibi bazında adedi.",
                new(Campaigns, [], [], [new("ownerTeam")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Bar)),
            new("marketing.campaigns.by-status", "Duruma göre kampanyalar", "Kampanyaların durum bazında adedi.",
                new(Campaigns, [], [], [new("status")], [new(null, Aggregation.Count)],
                    new("count", SortDirection.Descending), ChartKind.Pie)),
        ],
    };
}
