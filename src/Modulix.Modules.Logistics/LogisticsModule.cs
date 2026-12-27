using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Automation;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Hosting;
using Modulix.Modules.Logistics.Endpoints;
using Modulix.Modules.Logistics.Lifecycle;
using Modulix.Modules.Logistics.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Logistics;

/// <summary>
/// Lojistik (ADR-0038): sürücü kartı (dilim 3), sonra taşıma talebi, sevkiyat, sefer, teslim ve masraf. Araç kimliği Filo modülündedir
/// (<c>IVehicleDirectory</c>); sürücü <c>core.Person</c> kaydının uzantısıdır.
/// </summary>
public sealed class LogisticsModule : IModule, IModuleEndpoints, IModulePublicEndpoints
{
    public const string ModuleKey = "logistics";

    public static class Permissions
    {
        public const string ShipmentsRead = "logistics.shipments.read";
        public const string ShipmentsWrite = "logistics.shipments.write";
        public const string CarriersRead = "logistics.carriers.read";
        public const string CarriersWrite = "logistics.carriers.write";
        public const string LanesRead = "logistics.lanes.read";
        public const string LanesWrite = "logistics.lanes.write";
        public const string RatesRead = "logistics.rates.read";
        public const string RatesWrite = "logistics.rates.write";
        public const string CostsRead = "logistics.costs.read";
        public const string CostsWrite = "logistics.costs.write";
        public const string DriversRead = "logistics.drivers.read";
        public const string DriversWrite = "logistics.drivers.write";
        public const string RequestsRead = "logistics.requests.read";
        public const string RequestsWrite = "logistics.requests.write";
        public const string RequestsApprove = "logistics.requests.approve";
        public const string TripsRead = "logistics.trips.read";
        public const string TripsWrite = "logistics.trips.write";
        public const string FreightRead = "logistics.freight.read";
        public const string PlacesWrite = "logistics.places.write";
        public const string ExpensesRead = "logistics.expenses.read";
        public const string ExpensesWrite = "logistics.expenses.write";
        public const string ExpensesApprove = "logistics.expenses.approve";
    }

    /// <summary>Seçim listeleri (Y9b).</summary>
    public static class Lists
    {
        public const string TransportMode = "logistics.transport-mode";
        public const string ExpenseKind = "logistics.expense-kind";
    }

    /// <summary>
    /// Masraf türü kategorileri (ADR-0038 K10): kod türün adına değil kategorisine bakar. Yakıt litre ve kilometre taşır; ceza sürücüye rücu bilgisi
    /// taşır; geçiş ücreti, harcırah ve diğer ek alan taşımaz.
    /// </summary>
    public static class ExpenseKindCategories
    {
        public const string Fuel = "fuel";
        public const string Toll = "toll";
        public const string Allowance = "allowance";
        public const string Fine = "fine";
        public const string Other = "other";
    }

    /// <summary>Masrafın onaya bağlanabilen işlemi (ADR-0027 Ç6a.3): firma "onaylama"yı bir onay sürecine bağlayabilir.</summary>
    public static class ApprovalCommands
    {
        public const string ApproveExpense = "approve";
    }

    /// <summary>Taşıma türü kategorileri: kod türün adına değil kategorisine bakar (komple: araç tek müşteriye; parsiyel: araç paylaşılır).</summary>
    public static class TransportModeCategories
    {
        public const string Full = "full";
        public const string Partial = "partial";
    }

    public string Key => ModuleKey;

    /// <summary>Modüle özel uç noktalar (ADR-0046); genel kayıt uçları host'ta <c>OwnedRecords</c>'tan üretilir.</summary>
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        LogisticsEndpoints.MapEndpoints(routes);
        LogisticsTrackingEndpoints.MapInternal(routes);
    }

    /// <summary>Herkese açık müşteri takip sayfası (<c>/api/public/logistics-tracking/{tenant}/view</c>): bağlantı belirteci, hız sınırı ve gövde sınırıyla korunur.</summary>
    public void MapPublicEndpoints(IEndpointRouteBuilder routes) => LogisticsTrackingEndpoints.MapPublic(routes);

    /// <summary>
    /// Sistem kimliği (oturumsuz çağıran): herkese açık takip sayfası bu kimlikle, kendi tenant kapsamında ve yalnızca sevkiyat okuma izniyle çalışır.
    /// </summary>
    IReadOnlyList<EventSubscription> IModule.EventSubscriptions { get; } =
    [
        EventSubscription.For<LogisticsTrackingAnchor>(
            LogisticsTrackingEndpoints.TrackingIdentity,
            [DomainEventTypes.RecordDeleted],
            [Entities.Shipment],
            [Permissions.ShipmentsRead]),

        // Durum değişince müşteriye takip e-postası: sevkiyatı okur, takip bağlantısı satırını boru hattından yazar (portal kimliği salt okunur kalır).
        EventSubscription.For<LogisticsTrackingNotifier>(
            TrackingNotifyIdentity,
            [DomainEventTypes.RecordUpdated],
            [Entities.Shipment],
            [Permissions.ShipmentsRead, Permissions.ShipmentsWrite]),
    ];

    /// <summary>Müşteri durum e-postasının sistem kimliği.</summary>
    public const string TrackingNotifyIdentity = "logistics.tracking-notify";

    public string DisplayName => "Lojistik";

    /// <summary>Filo olmadan sefer açılır; araç ve dorse Filo'dan seçilir (ADR-0051).</summary>
    public IReadOnlyList<ModuleDependency> Dependencies { get; } =
    [
        new ModuleDependency("fleet", ModuleDependencyKind.Optional, "Seferde ve sürücüde araç ve dorse seçimi"),
        new ModuleDependency("crm", ModuleDependencyKind.Optional, "Müşteri kartındaki zaman çizelgesinde taşıma talepleri ve sevkiyatlar"),
        new ModuleDependency("accounting", ModuleDependencyKind.Optional, "Sefer masrafı fişi"),
        new ModuleDependency("orders", ModuleDependencyKind.Optional, "Planlanan teslimattan taşıma talebi açma"),
    ];

    /// <summary>Dış yapay zekâ asistanına okunabilir Lojistik kayıt türleri (ADR-0047 Ek A).</summary>
    IReadOnlyList<AiReadableRecord> IModule.AiReadableRecords { get; } =
    [
        new(Entities.TransportRequest, "Taşıma talebi: müşterinin istediği taşıma işi"),
        new(Entities.Shipment, "Sevkiyat: taşıma talebinden oluşan, takip edilen yük"),
        new(Entities.Trip, "Sefer: sevkiyatları taşıyan araç ve sürücü planı"),
        new(Entities.Lane, "Güzergâh: çıkış ve varış arasındaki düzenli taşıma hattı"),
    ];

    IReadOnlyList<PermissionDefinition> IModule.Permissions { get; } =
    [
        new(Permissions.ShipmentsRead, "Sevkiyatları görüntüler", "Sevkiyatlar"),
        new(Permissions.ShipmentsWrite, "Sevkiyat ekler ve düzenler", "Sevkiyatlar"),
        new(Permissions.CarriersRead, "Taşıyıcı anlaşmalarını görüntüler", "Taşıyıcılar"),
        new(Permissions.CarriersWrite, "Taşıyıcı anlaşması ekler, düzenler ve siler", "Taşıyıcılar"),
        new(Permissions.LanesRead, "Güzergâhları görüntüler", "Güzergâhlar"),
        new(Permissions.LanesWrite, "Güzergâh ekler, düzenler ve siler", "Güzergâhlar"),
        new(Permissions.RatesRead, "Güzergâh tarifelerini görüntüler (tutarlar için navlun izni de gerekir)", "Tarifeler"),
        new(Permissions.RatesWrite, "Güzergâh tarifesi ekler, düzenler ve siler (tutar girmek için navlun iznini de ister)", "Tarifeler"),
        new(Permissions.CostsRead, "Maliyetleri görüntüler", "Maliyetler"),
        new(Permissions.CostsWrite, "Maliyet ekler ve düzenler", "Maliyetler"),
        new(Permissions.DriversRead, "Sürücü kartlarını görüntüler", "Sürücüler"),
        new(Permissions.DriversWrite, "Sürücü kartı ekler ve düzenler; sürücü için kişi kaydı açar", "Sürücüler"),
        new(Permissions.RequestsRead, "Taşıma taleplerini görüntüler", "Taşıma talepleri"),
        new(Permissions.RequestsWrite, "Taşıma talebi açar, düzenler ve iptal eder", "Taşıma talepleri"),
        new(Permissions.RequestsApprove, "Taşıma talebini onaylar (sevkiyat açılır) ya da reddeder", "Taşıma talepleri"),
        new(Permissions.TripsRead, "Seferleri ve duraklarını görüntüler", "Seferler"),
        new(Permissions.TripsWrite, "Sefer planlar, araç ve sürücü atar, sevkiyat ekler, seferi yürütür ve iptal eder", "Seferler"),
        new(Permissions.PlacesWrite, "Yer defterine yer ekler, düzenler ve pasife alır (okumak için talep, sevkiyat ya da sefer okuma izni yeter)", "Yerler"),
        new(Permissions.FreightRead, "Navlun ve taşıyıcı hakedişi tutarlarını görür ve girer (sevkiyat ve sefer yazma izniyle birlikte)", "Navlun ve hakediş"),
        new(Permissions.ExpensesRead, "Sefer masraflarını görüntüler", "Sefer masrafları"),
        new(Permissions.ExpensesWrite, "Sefer masrafı girer, beklemedeki ya da reddedilen masrafı düzenler ve yeniden onaya gönderir; makbuz ekler", "Sefer masrafları"),
        new(Permissions.ExpensesApprove, "Sefer masrafını onaylar ya da reddeder", "Sefer masrafları"),
    ];

    /// <summary>
    /// Devre dışı bırakılan kişinin açık talep, sevkiyat ve seferleri devredilir (ADR-0004); kapananlar geçmiş olarak eski sorumlusunda kalır.
    /// Alt kayıtlar (durak, masraf, teslim kanıtı, takip bağlantısı) üst kaydı izler.
    /// </summary>
    IReadOnlyList<OwnedRecordType> IModule.OwnedRecords { get; } =
    [
        new(Entities.TransportRequest, "açık taşıma talebi", new Dictionary<string, string> { ["status"] = Domain.TransportRequest.Statuses.New }),
        new(Entities.Shipment, "açık sevkiyat", new Dictionary<string, string>
        {
            ["status"] = string.Join(',', Domain.Shipment.Statuses.Pending, Domain.Shipment.Statuses.Planned, Domain.Shipment.Statuses.Loading,
                Domain.Shipment.Statuses.InTransit),
        }),
        new(Entities.Trip, "açık sefer", new Dictionary<string, string>
        {
            ["status"] = string.Join(',', Domain.Trip.Statuses.Planning, Domain.Trip.Statuses.Ready, Domain.Trip.Statuses.InProgress),
        }),
    ];

    /// <summary>
    /// Masraf onaya gönderilebilir (ADR-0027 Dilim 4c): tutar ve para birimi kayıttan okunur. Firma masrafın onaylanmasını bir onay sürecine
    /// bağlayabilir (Ç6a.3); iş akışı onaylamadan önce onay kapısına sorar. Kayıt zaten kararla kilitlendiği için tutar onaydan sonra değişmez.
    /// </summary>
    IReadOnlyList<Core.Contracts.Approvals.ApprovalTargetDefinition> IModule.ApprovalTargets { get; } =
    [
        new(Entities.TripExpense, "Sefer masrafı", "description", "lojistik/masraflar")
        {
            AmountField = "amount",
            CurrencyField = "currency",
            Commands = [new(ApprovalCommands.ApproveExpense, "Masrafı onaylama")],
        },
    ];

    /// <summary>
    /// Hassas alanlar (ADR-0038 K11, dilim 7a): navlun ve hakediş tutarı ile para birimi. İzni olmayan kişiye alan gönderilmez, o alanı yazamaz ve ona
    /// göre süzemez; denetim kaydında değeri gizlenir. Para birimi tutarsız tek başına anlamsız olduğu için tutarla birlikte korunur (yetkisiz kişi
    /// mevcut tutarın para birimini değiştirmesin).
    /// </summary>
    IReadOnlyList<SensitiveFields> IModule.SensitiveFields { get; } =
    [
        new(Entities.Shipment, Permissions.FreightRead, ["freightAmount", "freightCurrency"]),
        new(Entities.Trip, Permissions.FreightRead, ["settlementAmount", "settlementCurrency"]),
        new(Entities.LaneRate, Permissions.FreightRead, ["amount", "currency"]),
    ];

    /// <summary>Kural altyapısında kullanılan kayıt türleri (ADR-0027).</summary>
    public static class AutomationEntityKeys
    {
        public const string Shipment = Entities.Shipment;
        public const string TransportRequest = Entities.TransportRequest;
        public const string Trip = Entities.Trip;
        public const string TripExpense = Entities.TripExpense;
    }

    /// <summary>
    /// Kural altyapısı yetenekleri (ADR-0027, ADR-0038 dilim 4): taşıma talebi ve sevkiyat kayıt olayları (durum geçişleri güncelleme olayıdır),
    /// zamanlanmış ve tarihe bağlı tarama (ör. "yükleme gününe 1 gün kala hâlâ planlanmamış sevkiyat"). Eski iskelet beyanındaki belge durumu ve
    /// kapasite alanları kayıtta olmadığı için kaldırıldı; belge ve kapasite uygunluğu sefer atamasında gelir (dilim 5). Araç beyanı Filo'dadır.
    /// </summary>
    AutomationCapabilities IModule.Automation { get; } = new()
    {
        Entities =
        [
            new(AutomationEntityKeys.TransportRequest, "Taşıma talebi", Permissions.RequestsRead)
            {
                RecordSource = typeof(LogisticsAutomationRecordSource), LabelField = "cargoDescription",
            },
            new(AutomationEntityKeys.Shipment, "Sevkiyat", Permissions.ShipmentsRead)
            {
                RecordSource = typeof(LogisticsAutomationRecordSource), LabelField = "cargoDescription",
            },
            new(AutomationEntityKeys.Trip, "Sefer", Permissions.TripsRead)
            {
                RecordSource = typeof(LogisticsAutomationRecordSource), LabelField = "number",
            },
            // Masraf: kayıt olayları ("tutarı eşiği aşan masraf onaya gitsin") ve tarama (beklemede kalan masraf için hatırlatma).
            new(AutomationEntityKeys.TripExpense, "Sefer masrafı", Permissions.ExpensesRead)
            {
                RecordSource = typeof(LogisticsAutomationRecordSource), LabelField = "description",
            },
        ],
        Events =
        [
            new("logistics.transport-request.created", AutomationEntityKeys.TransportRequest, DomainEventTypes.RecordCreated, "Taşıma talebi açıldı"),
            new("logistics.transport-request.updated", AutomationEntityKeys.TransportRequest, DomainEventTypes.RecordUpdated, "Taşıma talebi güncellendi"),
            new("logistics.shipment.created", AutomationEntityKeys.Shipment, DomainEventTypes.RecordCreated, "Sevkiyat oluşturuldu"),
            new("logistics.shipment.updated", AutomationEntityKeys.Shipment, DomainEventTypes.RecordUpdated, "Sevkiyat güncellendi"),
            new("logistics.trip.created", AutomationEntityKeys.Trip, DomainEventTypes.RecordCreated, "Sefer açıldı"),
            new("logistics.trip.updated", AutomationEntityKeys.Trip, DomainEventTypes.RecordUpdated, "Sefer güncellendi"),
            new("logistics.trip-expense.created", AutomationEntityKeys.TripExpense, DomainEventTypes.RecordCreated, "Sefer masrafı girildi"),
            new("logistics.trip-expense.updated", AutomationEntityKeys.TripExpense, DomainEventTypes.RecordUpdated, "Sefer masrafı güncellendi"),

            // İş olayları (ADR-0039): teslim komutu yayınlar; kuralda "İş olayı" tetikleyicisiyle kullanılır.
            new(Events.ShipmentDelivered, AutomationEntityKeys.Shipment, Events.ShipmentDelivered, "Sevkiyat teslim edildi"),
            new(Events.ShipmentDeliveryFailed, AutomationEntityKeys.Shipment, Events.ShipmentDeliveryFailed, "Sevkiyat teslim edilemedi"),
        ],
        Templates = Automation.LogisticsAutomationTemplates.All,
        Fields = [.. CargoAutomationFields(AutomationEntityKeys.TransportRequest, Domain.TransportRequest.Statuses.All, RequestStatusLabels),
            .. CargoAutomationFields(AutomationEntityKeys.Shipment, Domain.Shipment.Statuses.All, ShipmentStatusLabels),
            new(AutomationEntityKeys.Trip, "status", "Durum", AutomationFieldType.Choice)
            {
                Options = [.. Domain.Trip.Statuses.All.Select(s => new AutomationOption(s, TripStatusLabels[s]))],
            },
            new(AutomationEntityKeys.Trip, "number", "Sefer no", AutomationFieldType.Text),
            new(AutomationEntityKeys.Trip, "statusReason", "İptal / durum gerekçesi", AutomationFieldType.Text),
            new(AutomationEntityKeys.Trip, "plannedStart", "Planlanan başlangıç", AutomationFieldType.Date)
            {
                Hint = "\"Sefere 1 gün kala hâlâ hazır olmayan sefer\" gibi uyarılar için tarihe bağlı tetikleyicide kullanın.",
            },
            new(AutomationEntityKeys.Trip, "plannedEnd", "Planlanan bitiş", AutomationFieldType.Date),
            new(AutomationEntityKeys.Trip, "vehicleId", "Araç (kimlik)", AutomationFieldType.Text),
            new(AutomationEntityKeys.Trip, "driverId", "Sürücü (kimlik)", AutomationFieldType.Text),
            new(AutomationEntityKeys.TripExpense, "status", "Durum", AutomationFieldType.Choice)
            {
                Options = [.. Domain.TripExpense.Statuses.All.Select(s => new AutomationOption(s, ExpenseStatusLabels[s]))],
            },
            new(AutomationEntityKeys.TripExpense, "kindKey", "Masraf türü (anahtar)", AutomationFieldType.Text),
            new(AutomationEntityKeys.TripExpense, "description", "Açıklama", AutomationFieldType.Text),
            new(AutomationEntityKeys.TripExpense, "amount", "Tutar", AutomationFieldType.Number),
            new(AutomationEntityKeys.TripExpense, "currency", "Para birimi", AutomationFieldType.Text),
            new(AutomationEntityKeys.TripExpense, "expenseDate", "Masraf tarihi", AutomationFieldType.Date),
            new(AutomationEntityKeys.TripExpense, "tripId", "Sefer (kimlik)", AutomationFieldType.Text)],
    };

    public static IReadOnlyDictionary<string, string> TripStatusLabels { get; } = new Dictionary<string, string>
    {
        [Domain.Trip.Statuses.Planning] = "Planlanıyor",
        [Domain.Trip.Statuses.Ready] = "Hazır",
        [Domain.Trip.Statuses.InProgress] = "Yolda",
        [Domain.Trip.Statuses.Completed] = "Tamamlandı",
        [Domain.Trip.Statuses.Cancelled] = "İptal edildi",
    };

    private static readonly Dictionary<string, string> CostAllocationLabels = new()
    {
        [Domain.CostAllocations.None] = "Dağıtma",
        [Domain.CostAllocations.Freight] = "Navlun payı",
        [Domain.CostAllocations.Weight] = "Ağırlık payı",
        [Domain.CostAllocations.Equal] = "Sevkiyat başına eşit",
    };

    public static IReadOnlyDictionary<string, string> StopTypeLabels { get; } = new Dictionary<string, string>
    {
        [Domain.TripStop.Types.Loading] = "Yükleme",
        [Domain.TripStop.Types.Unloading] = "Boşaltma",
        [Domain.TripStop.Types.Border] = "Sınır / gümrük",
        [Domain.TripStop.Types.Rest] = "Mola",
        [Domain.TripStop.Types.EmptyReturn] = "Boş dönüş",
    };

    /// <summary>Firma ayarları (Y6): sefer uygunluğunda süreli belge kuralı (ADR-0038 bölüm 9 madde 3: varsayılan uyarı, ayarla engel).</summary>
    public static class SettingKeys
    {
        public const string CredentialCheck = "logistics.trips.credential-check";

        /// <summary>Talep ve sevkiyatta ülke gönderilmediğinde kullanılan ülke (ISO 3166-1 alfa-2; ADR-0043 K2).</summary>
        public const string DefaultCountry = "logistics.default-country";

        /// <summary>Sefer iptal edilince bekleyen masraflar ne olur (ADR-0038 bölüm 30): beklemede kalır (varsayılan) ya da reddedilir.</summary>
        public const string CancelPendingExpenses = "logistics.trips.cancel-pending-expenses";

        /// <summary>Müşteri takip bağlantısı açık mı (varsayılan evet); kapalıyken üretme 409, herkese açık sayfa 404 döner.</summary>
        public const string TrackingEnabled = "logistics.tracking.enabled";

        /// <summary>Talep yanıtı hedef süresi (saat, 1..720); boşsa hedef yoktur.</summary>
        public const string RequestResponseTargetHours = "logistics.request-response-target-hours";

        /// <summary>Kârlılık raporunda ortak sefer maliyetinin dağıtım tipi (<see cref="Domain.CostAllocations"/>); varsayılan navlun payı.</summary>
        public const string CostAllocation = "logistics.profitability.cost-allocation";
    }

    /// <summary>Sefer iptalinde bekleyen masraflar: beklemede kalır, onaylayan karar verir (varsayılan) ya da iptalle aynı işlemde reddedilir.</summary>
    public static class CancelPendingExpenseModes
    {
        public const string Keep = "keep";
        public const string Reject = "reject";
    }

    /// <summary>Belge kuralı değerleri: uyar (onay uyarıyla verilir) ya da engelle (onay verilmez).</summary>
    public static class CredentialCheckModes
    {
        public const string Warn = "warn";
        public const string Block = "block";
    }

    IReadOnlyList<SettingDefinition> IModule.Settings { get; } =
    [
        new(SettingKeys.CredentialCheck, "Sefer: süresi dolan belge", "Lojistik", SettingType.Choice, CredentialCheckModes.Warn)
        {
            Description = "Seferi hazır yaparken araç, dorse ya da sürücü belgesinin (muayene, sigorta, ehliyet, SRC…) süresi doluyorsa ne olsun? Uyar: onay uyarıyla verilir ve uyarı seferde saklanır. Engelle: belge yenilenmeden sefer hazır olmaz.",
            Options = [new SettingOption(CredentialCheckModes.Warn, "Uyar"), new SettingOption(CredentialCheckModes.Block, "Engelle")],
        },
        new(SettingKeys.DefaultCountry, "Varsayılan ülke", "Lojistik", SettingType.Text, Domain.CargoEntity.DefaultCountry)
        {
            Description = "Taşıma talebi ve sevkiyatta yükleme ya da teslim ülkesi girilmediğinde kullanılan ülke. ISO 3166-1 alfa-2 kodu yazın (ör. TR, DE, BG). Geçersiz değer Türkiye (TR) sayılır.",
            MaxLength = 2,
        },
        new(SettingKeys.CancelPendingExpenses, "Sefer iptali: bekleyen masraflar", "Lojistik", SettingType.Choice, CancelPendingExpenseModes.Keep)
        {
            Description = "Sefer iptal edilince onay bekleyen masraflar ne olsun? Beklemede kalsın: masraf onaylayana kalır; onaylayan gerekçeyle onaylar, reddeder ya da başka sefere aktarır (sefer başlamadan yapılmış gerçek harcama kaybolmaz). Reddedilsin: iptalle aynı işlemde \"Sefer iptal edildi\" gerekçesiyle reddedilir; gerçek bir harcamaysa masraf yeniden onaya gönderilir. Reddedilmiş ve onaylanmış masraflar değişmez.",
            Options = [new SettingOption(CancelPendingExpenseModes.Keep, "Beklemede kalsın"), new SettingOption(CancelPendingExpenseModes.Reject, "Reddedilsin")],
        },
        new(SettingKeys.TrackingEnabled, "Müşteri takip bağlantısı", "Lojistik", SettingType.Choice, "true")
        {
            Description = "Evet seçilirse sevkiyat için müşteriye verilebilecek takip bağlantısı üretilebilir ve herkese açık takip sayfası çalışır. Hayır seçilirse yeni bağlantı üretilemez ve mevcut bağlantılar açılmaz (bağlantılar silinmez, ayar açılınca yeniden çalışır).",
            Options = [new SettingOption("true", "Evet"), new SettingOption("false", "Hayır")],
        },
        new(SettingKeys.RequestResponseTargetHours, "Talep yanıtı: hedef süre (saat)", "Lojistik", SettingType.Text)
        {
            Description = "Yeni bir taşıma talebine kaç saat içinde yanıt (onay, ret ya da iptal) verilmesi hedeflenir? 1 ile 720 arası tam sayı yazın. Boş bırakılırsa hedef yoktur.",
            MaxLength = 3,
            Pattern = @"^([1-9]\d?|[1-6]\d\d|7[01]\d|720)$",
            PatternMessage = "1 ile 720 arasında bir tam sayı yazın.",
        },
        new(SettingKeys.CostAllocation, "Kârlılık: ortak sefer maliyeti dağıtımı", "Lojistik", SettingType.Choice, Domain.CostAllocations.Freight)
        {
            Description = "Kârlılık raporunun müşteri ve güzergâh kırılımında ortak seferin maliyeti nasıl dağıtılsın? Dağıtma: yalnız dağıtılmayan sefer olarak sayılır. Navlun payı, ağırlık payı ya da sevkiyat başına eşit dağıtılabilir. Navlunsuz sevkiyatı olan ya da para birimi karışık sefer dağıtılmaz.",
            Options =
            [
                new SettingOption(Domain.CostAllocations.None, "Dağıtma"),
                new SettingOption(Domain.CostAllocations.Freight, "Navlun payı"),
                new SettingOption(Domain.CostAllocations.Weight, "Ağırlık payı"),
                new SettingOption(Domain.CostAllocations.Equal, "Sevkiyat başına eşit"),
            ],
        },
    ];

    /// <summary>Durum anahtarı → görünen ad (kural editörü, denetim kaydı, arayüz).</summary>
    public static IReadOnlyDictionary<string, string> RequestStatusLabels { get; } = new Dictionary<string, string>
    {
        [Domain.TransportRequest.Statuses.New] = "Yeni",
        [Domain.TransportRequest.Statuses.Approved] = "Onaylandı",
        [Domain.TransportRequest.Statuses.Rejected] = "Reddedildi",
        [Domain.TransportRequest.Statuses.Cancelled] = "İptal edildi",
    };

    public static IReadOnlyDictionary<string, string> ShipmentStatusLabels { get; } = new Dictionary<string, string>
    {
        [Domain.Shipment.Statuses.Pending] = "Planlama bekliyor",
        [Domain.Shipment.Statuses.Planned] = "Planlandı",
        [Domain.Shipment.Statuses.Loading] = "Yükleniyor",
        [Domain.Shipment.Statuses.InTransit] = "Yolda",
        [Domain.Shipment.Statuses.Delivered] = "Teslim edildi",
        [Domain.Shipment.Statuses.Partial] = "Kısmi teslim",
        [Domain.Shipment.Statuses.Failed] = "Teslim edilemedi",
        [Domain.Shipment.Statuses.Cancelled] = "İptal edildi",
    };

    private static IEnumerable<AutomationFieldDefinition> CargoAutomationFields(string entity, IReadOnlyList<string> statuses, IReadOnlyDictionary<string, string> labels) =>
    [
        new(entity, "status", "Durum", AutomationFieldType.Choice) { Options = [.. statuses.Select(s => new AutomationOption(s, labels[s]))] },
        new(entity, "cargoDescription", "Yük tanımı", AutomationFieldType.Text),
        new(entity, "transportModeKey", "Taşıma türü (anahtar)", AutomationFieldType.Text),
        new(entity, "pickupCity", "Yükleme şehri", AutomationFieldType.Text),
        new(entity, "pickupCountry", "Yükleme ülkesi (ISO kodu)", AutomationFieldType.Text),
        new(entity, "deliveryCity", "Teslim şehri", AutomationFieldType.Text),
        new(entity, "deliveryCountry", "Teslim ülkesi (ISO kodu)", AutomationFieldType.Text),
        new(entity, "international", "Uluslararası (ülkeler farklı)", AutomationFieldType.Boolean),
        new(entity, "pickupDate", "Yükleme günü", AutomationFieldType.Date) { Hint = "\"Yükleme gününe 1 gün kala\" gibi uyarılar için tarihe bağlı tetikleyicide kullanın." },
        new(entity, "deliveryBy", "En geç teslim", AutomationFieldType.Date),
        new(entity, "weightKg", "Ağırlık (kg)", AutomationFieldType.Number),
        new(entity, "hazardous", "Tehlikeli madde (ADR)", AutomationFieldType.Boolean),
    ];

    IReadOnlyList<RoleTemplate> IModule.RoleTemplates { get; } =
    [
        new(
            "logistics.operations",
            "Operasyon",
            "Taşıma taleplerini açar; sevkiyatları, seferleri, taşıyıcıları ve sürücü kartlarını görüntüler ve düzenler; maliyetleri görüntüler; sefer masrafı girer. Talep ve masraf onaylamaz. Sipariş açıksa siparişleri görüntüler (tutarlar hariç).",
            [
                Permissions.RequestsRead, Permissions.RequestsWrite,
                Permissions.ShipmentsRead, Permissions.ShipmentsWrite,
                Permissions.TripsRead, Permissions.TripsWrite,
                Permissions.CarriersRead, Permissions.CarriersWrite,
                Permissions.LanesRead, Permissions.LanesWrite,
                Permissions.RatesRead,
                Permissions.CostsRead,
                Permissions.ExpensesRead, Permissions.ExpensesWrite,
                Permissions.DriversRead, Permissions.DriversWrite,
                Permissions.PlacesWrite,
            ])
        {
            DependencyPermissions = [OrdersAccess.OrdersRead],
        },
        new(
            "logistics.manager",
            "Operasyon müdürü",
            "Operasyonun bütün işleri, taşıma talebinin ve sefer masrafının onayı ya da reddi. Sipariş açıksa siparişleri görüntüler (tutarlar hariç).",
            [
                Permissions.RequestsRead, Permissions.RequestsWrite, Permissions.RequestsApprove,
                Permissions.ShipmentsRead, Permissions.ShipmentsWrite,
                Permissions.TripsRead, Permissions.TripsWrite,
                Permissions.CarriersRead, Permissions.CarriersWrite,
                Permissions.LanesRead, Permissions.LanesWrite,
                Permissions.RatesRead, Permissions.RatesWrite,
                Permissions.CostsRead, Permissions.CostsWrite,
                Permissions.DriversRead, Permissions.DriversWrite,
                Permissions.FreightRead,
                Permissions.ExpensesRead, Permissions.ExpensesWrite, Permissions.ExpensesApprove,
                Permissions.PlacesWrite,
            ])
        {
            DependencyPermissions = [OrdersAccess.OrdersRead],
        },
    ];

    public static class Entities
    {
        public const string Driver = "logistics.driver";
        public const string CarrierTerms = "logistics.carrier-terms";
        public const string Lane = "logistics.lane";
        public const string LaneRate = "logistics.lane-rate";
        public const string TransportRequest = "logistics.transport-request";
        public const string Shipment = "logistics.shipment";
        public const string Trip = "logistics.trip";
        public const string TripStop = "logistics.trip-stop";
        public const string DeliveryProof = "logistics.delivery-proof";
        public const string TrackingLink = "logistics.tracking-link";
        public const string TripExpense = "logistics.trip-expense";
    }

    /// <summary>
    /// Taşıma türü (Y9b): hazır değerler örnektir; tenant kendi türlerini ekler, yeni türde kategori seçilir (komple / parsiyel). Kod türün adına
    /// değil kategorisine bakar (ör. sefer planlamasında parsiyel yükler birleştirilir, dilim 5).
    /// </summary>
    IReadOnlyList<ChoiceListDefinition> IModule.ChoiceLists { get; } =
    [
        new(
            Lists.TransportMode,
            "Taşıma türü",
            Entities.TransportRequest,
            "transportModeKey",
            Required: true,
            [new(TransportModeCategories.Full, "Komple (araç tek müşteriye)"), new(TransportModeCategories.Partial, "Parsiyel (araç paylaşılır)")],
            [
                new("Ftl", "Komple (FTL)", TransportModeCategories.Full),
                new("Express", "Ekspres (özel araç)", TransportModeCategories.Full),
                new("Ltl", "Parsiyel (LTL)", TransportModeCategories.Partial),
                new("Groupage", "Grupaj", TransportModeCategories.Partial),
            ])
        {
            Default = "Ftl",
        },
        // Masraf türü (ADR-0038 K10): hazır değerler örnektir; firma kendi türlerini ekler, yeni türde kategori seçilir. Kod kategoriye bakar:
        // yakıt litre ve kilometre taşır, ceza sürücüye rücu bilgisi taşır. Varsayılan "Diğer": yakıt ek alan ister, bilinçli seçilmelidir.
        new(
            Lists.ExpenseKind,
            "Masraf türü",
            Entities.TripExpense,
            "kindKey",
            Required: true,
            [
                new(ExpenseKindCategories.Fuel, "Yakıt"),
                new(ExpenseKindCategories.Toll, "Geçiş ücreti (köprü, otoyol, vinyet)"),
                new(ExpenseKindCategories.Allowance, "Harcırah"),
                new(ExpenseKindCategories.Fine, "Trafik cezası"),
                new(ExpenseKindCategories.Other, "Diğer"),
            ],
            [
                new("Fuel", "Yakıt", ExpenseKindCategories.Fuel),
                new("Toll", "Köprü / otoyol geçişi", ExpenseKindCategories.Toll),
                new("Allowance", "Harcırah", ExpenseKindCategories.Allowance),
                new("Fine", "Trafik cezası", ExpenseKindCategories.Fine),
                new("Parking", "Otopark", ExpenseKindCategories.Other),
                new("Repair", "Yolda onarım / lastik", ExpenseKindCategories.Other),
                new("Other", "Diğer", ExpenseKindCategories.Other),
            ])
        {
            Default = "Other",
        },
    ];

    /// <summary>Platform ilişki rolleri (ADR-0029 K9): taşeron sürücünün çalıştığı firma bu roldedir.</summary>
    public static class RelationshipRoles
    {
        public const string Carrier = "tasiyici";
    }

    /// <summary>Filo araç türü kategorisi (Filo modülünün <c>VehicleKindCategories.Towed</c> değeri; sözleşme metnidir, proje başvurusu değil).</summary>
    public const string VehicleKindTowed = "towed";

    /// <summary>İş olayı türleri ve payload alanları (ADR-0039, ADR-0038 K8); yayıncı aynı listeleri kullanır.</summary>
    public static class Events
    {
        public const string ShipmentDelivered = "logistics.shipment.delivered";
        public const string ShipmentDeliveryFailed = "logistics.shipment.delivery-failed";

        /// <summary>Sevkiyat kaydının alanları (komutun döndürdüğü kayıttan alınır).</summary>
        public static IReadOnlyList<string> ShipmentFields { get; } =
            ["customerPartyId", "senderPartyId", "receiverPartyId", "tripId", "transportModeKey", "deliveryCity", "weightKg", "volumeM3", "palletCount", "status"];

        /// <summary>Kaynağı sipariş olan talebin sevkiyatında yüke konan kaynak kimlikleri (sipariş ve teslimat); diğer sevkiyatlarda yükte yoktur.</summary>
        public static IReadOnlyList<string> SourceFields { get; } = ["sourceOrderId", "sourceDeliveryId"];

        /// <summary>Teslim ve kısmi teslim: sevkiyat alanları + teslim kanıtından türetilen alanlar (kayıtta karşılığı yok, hassas sayılmaz).</summary>
        public static IReadOnlyList<string> ShipmentDeliveredFields { get; } =
            [.. ShipmentFields, "proofId", "outcome", "receivedAt", "receivedBy", "damaged", "shortage", .. SourceFields];

        public static IReadOnlyList<string> ShipmentDeliveryFailedFields { get; } =
            [.. ShipmentFields, "proofId", "outcome", "receivedAt", "failureReason", .. SourceFields];
    }

    /// <summary>
    /// İş olayı beyanları (ADR-0039): teslim ve kısmi teslim ADR-0037 "teslim → faturalanabilir kalem" köprüsünün ve kuralların tetikleyicisidir;
    /// başarısız teslim ayrı olaydır (faturalanabilir kalem üretmez).
    /// </summary>
    IReadOnlyList<BusinessEventDefinition> IModule.BusinessEvents { get; } =
    [
        new(Events.ShipmentDelivered, 1, Entities.Shipment, "Sevkiyat teslim edildi", Events.ShipmentDeliveredFields),
        new(Events.ShipmentDeliveryFailed, 1, Entities.Shipment, "Sevkiyat teslim edilemedi", Events.ShipmentDeliveryFailedFields),
    ];

    /// <summary>Denetim kaydında görünen kayıt türleri (Y5).</summary>
    IReadOnlyList<AuditedEntity> IModule.AuditedEntities { get; } =
    [
        new(Entities.Driver, "Sürücü", Permissions.DriversRead, new Dictionary<string, string>
        {
            ["personId"] = "Kişi", ["driverType"] = "Sürücü tipi", ["carrierPartyId"] = "Taşıyıcı firma",
            ["defaultVehicleId"] = "Varsayılan araç", ["status"] = "Durum", ["notes"] = "Notlar", ["userId"] = "Kullanıcı hesabı",
        }, "personId")
        {
            UserFields = ["userId"],
            References = new Dictionary<string, string> { ["personId"] = SharedEntities.Person, ["carrierPartyId"] = SharedEntities.Party },
        },
        new(Entities.CarrierTerms, "Taşıyıcı anlaşması", Permissions.CarriersRead, new Dictionary<string, string>
        {
            ["carrierPartyId"] = "Taşıyıcı firma", ["title"] = "Anlaşma adı", ["agreementNo"] = "Anlaşma no", ["validFrom"] = "Başlangıç",
            ["validTo"] = "Bitiş", ["currency"] = "Para birimi", ["paymentTermDays"] = "Ödeme vadesi (gün)", ["rateNote"] = "Ücret anlaşması",
            ["performanceNote"] = "Performans notu", ["isActive"] = "Etkin",
        }, "title")
        {
            References = new Dictionary<string, string> { ["carrierPartyId"] = SharedEntities.Party },
        },
        new(Entities.Lane, "Güzergâh", Permissions.LanesRead, new Dictionary<string, string>
        {
            ["partyId"] = "Firma", ["role"] = "Rol", ["originCity"] = "Çıkış şehri", ["originCountry"] = "Çıkış ülkesi",
            ["destinationCity"] = "Varış şehri", ["destinationCountry"] = "Varış ülkesi", ["transportModeKey"] = "Taşıma türü",
            ["vehicleType"] = "Araç tipi", ["frequency"] = "Sıklık", ["notes"] = "Notlar", ["isActive"] = "Etkin",
        }, "originCity")
        {
            References = new Dictionary<string, string> { ["partyId"] = SharedEntities.Party },
        },
        new(Entities.LaneRate, "Güzergâh tarifesi", Permissions.RatesRead, new Dictionary<string, string>
        {
            ["laneId"] = "Güzergâh", ["validFrom"] = "Başlangıç", ["validTo"] = "Bitiş", ["currency"] = "Para birimi",
            ["amount"] = "Tutar", ["unit"] = "Birim", ["isActive"] = "Etkin", ["notes"] = "Notlar",
        }, "validFrom"),
        CargoAudit(Entities.TransportRequest, "Taşıma talebi", Permissions.RequestsRead, RequestStatusLabels,
            new Dictionary<string, string> { ["source"] = "Kaynak", ["externalRef"] = "Dış referans", ["shipmentId"] = "Sevkiyat" }),
        CargoAudit(Entities.Shipment, "Sevkiyat", Permissions.ShipmentsRead, ShipmentStatusLabels,
            new Dictionary<string, string>
            {
                ["requestId"] = "Taşıma talebi", ["tripId"] = "Sefer", ["freightAmount"] = "Navlun", ["freightCurrency"] = "Navlun para birimi",
            }),
        new(Entities.Trip, "Sefer", Permissions.TripsRead, new Dictionary<string, string>
        {
            ["number"] = "Sefer no", ["plannedStart"] = "Planlanan başlangıç", ["plannedEnd"] = "Planlanan bitiş", ["vehicleId"] = "Araç",
            ["trailerId"] = "Dorse", ["driverId"] = "Sürücü", ["coDriverId"] = "İkinci sürücü", ["carrierPartyId"] = "Taşıyıcı firma",
            ["settlementAmount"] = "Hakediş", ["settlementCurrency"] = "Hakediş para birimi", ["ownerId"] = "Sorumlu",
            ["costAllocation"] = "Maliyet dağıtım tipi", ["notes"] = "Notlar", ["status"] = "Durum", ["statusReason"] = "Not / gerekçe",
        }, "number")
        {
            UserFields = ["ownerId"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>>
            {
                ["status"] = TripStatusLabels,
                ["costAllocation"] = CostAllocationLabels,
            },
            References = new Dictionary<string, string> { ["carrierPartyId"] = SharedEntities.Party },
        },
        new(Entities.TripStop, "Sefer durağı", Permissions.TripsRead, new Dictionary<string, string>
        {
            ["tripId"] = "Sefer", ["sequence"] = "Sıra", ["stopType"] = "Tür", ["city"] = "Şehir", ["address"] = "Adres",
            ["plannedAt"] = "Planlanan varış", ["arrivedAt"] = "Gerçekleşen varış", ["notes"] = "Notlar", ["shipmentId"] = "Sevkiyat",
        }, "city")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["stopType"] = StopTypeLabels },
        },
        new(Entities.TrackingLink, "Müşteri takip bağlantısı", Permissions.ShipmentsRead, new Dictionary<string, string>
        {
            ["shipmentId"] = "Sevkiyat", ["revokedAt"] = "İptal zamanı",
        }, "shipmentId"),
        new(Entities.DeliveryProof, "Teslim kanıtı", Permissions.ShipmentsRead, new Dictionary<string, string>
        {
            ["shipmentId"] = "Sevkiyat", ["outcome"] = "Sonuç", ["receivedBy"] = "Teslim alan", ["receivedAt"] = "Teslim zamanı",
            ["damaged"] = "Hasarlı", ["shortage"] = "Eksik", ["failureReason"] = "Başarısız teslim nedeni", ["notes"] = "Notlar",
        }, "receivedBy")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["outcome"] = DeliveryOutcomeLabels },
        },
        new(Entities.TripExpense, "Sefer masrafı", Permissions.ExpensesRead, new Dictionary<string, string>
        {
            ["tripId"] = "Sefer", ["kindKey"] = "Masraf türü", ["description"] = "Açıklama", ["expenseDate"] = "Masraf tarihi", ["amount"] = "Tutar",
            ["currency"] = "Para birimi", ["vatAmount"] = "KDV", ["supplierPartyId"] = "Tedarikçi", ["liters"] = "Litre", ["odometerKm"] = "Kilometre",
            ["chargeToDriver"] = "Sürücüye rücu", ["status"] = "Durum", ["statusReason"] = "Gerekçe",
        }, "description")
        {
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["status"] = ExpenseStatusLabels },
            References = new Dictionary<string, string> { ["supplierPartyId"] = SharedEntities.Party },
        },
    ];

    public static IReadOnlyDictionary<string, string> ExpenseStatusLabels { get; } = new Dictionary<string, string>
    {
        [Domain.TripExpense.Statuses.Pending] = "Beklemede",
        [Domain.TripExpense.Statuses.Approved] = "Onaylandı",
        [Domain.TripExpense.Statuses.Rejected] = "Reddedildi",
    };

    public static IReadOnlyDictionary<string, string> DeliveryOutcomeLabels { get; } = new Dictionary<string, string>
    {
        [Domain.DeliveryProof.Outcomes.Delivered] = "Teslim edildi",
        [Domain.DeliveryProof.Outcomes.Partial] = "Kısmi teslim",
        [Domain.DeliveryProof.Outcomes.Failed] = "Teslim edilemedi",
    };

    private static AuditedEntity CargoAudit(
        string entity, string name, string permission, IReadOnlyDictionary<string, string> statuses, IReadOnlyDictionary<string, string> extra) =>
        new(entity, name, permission, new Dictionary<string, string>(extra)
        {
            ["customerPartyId"] = "Müşteri", ["senderPartyId"] = "Gönderen", ["receiverPartyId"] = "Alıcı", ["transportModeKey"] = "Taşıma türü",
            ["pickupCity"] = "Yükleme şehri", ["pickupCountry"] = "Yükleme ülkesi", ["pickupAddress"] = "Yükleme adresi",
            ["deliveryCity"] = "Teslim şehri", ["deliveryCountry"] = "Teslim ülkesi", ["deliveryAddress"] = "Teslim adresi",
            ["pickupDate"] = "Yükleme günü", ["deliveryBy"] = "En geç teslim", ["cargoDescription"] = "Yük tanımı", ["weightKg"] = "Ağırlık (kg)",
            ["volumeM3"] = "Hacim (m³)", ["palletCount"] = "Palet", ["loadingMeters"] = "Yükleme metresi (LDM)", ["hazardous"] = "Tehlikeli madde",
            ["notes"] = "Notlar", ["status"] = "Durum", ["statusReason"] = "Gerekçe", ["ownerId"] = "Sorumlu",
        }, "cargoDescription")
        {
            UserFields = ["ownerId"],
            Options = new Dictionary<string, IReadOnlyDictionary<string, string>> { ["status"] = statuses },
            References = new Dictionary<string, string>
            {
                ["customerPartyId"] = SharedEntities.Party, ["senderPartyId"] = SharedEntities.Party, ["receiverPartyId"] = SharedEntities.Party,
            },
        };

    IReadOnlyList<CustomizableEntity> IModule.CustomizableEntities { get; } =
    [
        new(Entities.Driver, "Sürücü"),
        new(Entities.CarrierTerms, "Taşıyıcı anlaşması"),
        new(Entities.Lane, "Güzergâh"),
        new(Entities.TransportRequest, "Taşıma talebi"),
        new(Entities.Shipment, "Sevkiyat"),
        new(Entities.Trip, "Sefer"),
    ];

    IReadOnlyList<LookupDefinition> IModule.Lookups => LogisticsLookupDefinitions.All;

    /// <summary>
    /// Ortak kayıtlar (ADR-0006): sürücü bir kişidir; sürücü yazma izni olan, sürücü için kişi kaydı da açabilir (ad, telefon). Taşeron
    /// sürücünün taşıyıcısı firmadır, okunur. Lojistik firma oluşturmaz.
    /// </summary>
    IReadOnlyList<SharedRecordAccess> IModule.SharedRecordAccess { get; } =
    [
        new(SharedEntities.Person, Permissions.DriversRead, Permissions.DriversWrite),
        new(SharedEntities.Place, Permissions.RequestsRead),
        new(SharedEntities.Place, Permissions.TripsRead),
        new(SharedEntities.Place, Permissions.ShipmentsRead, Permissions.PlacesWrite),
        new(SharedEntities.Party, Permissions.DriversRead),
        new(SharedEntities.Party, Permissions.CarriersRead),
        new(SharedEntities.Party, Permissions.LanesRead),
        new(SharedEntities.Party, Permissions.RequestsRead),
        new(SharedEntities.Party, Permissions.ShipmentsRead),
        new(SharedEntities.Party, Permissions.TripsRead),
        new(SharedEntities.Party, Permissions.ExpensesRead),
    ];

    /// <summary>Kişinin ve firmanın nerede kullanıldığı (silme ve birleştirme koruması).</summary>
    IReadOnlyList<SharedRecordReference> IModule.SharedRecordReferences { get; } =
    [
        new(SharedEntities.Person, Entities.Driver, "personId", "sürücü kartı"),
        new(SharedEntities.Party, Entities.Driver, "carrierPartyId", "sürücü (taşıyıcı)"),
        new(SharedEntities.Party, Entities.CarrierTerms, "carrierPartyId", "taşıyıcı anlaşması"),
        new(SharedEntities.Party, Entities.Lane, "partyId", "güzergâh"),
        new(SharedEntities.Party, Entities.TransportRequest, "customerPartyId", "taşıma talebi (müşteri)"),
        new(SharedEntities.Party, Entities.TransportRequest, "senderPartyId", "taşıma talebi (gönderen)"),
        new(SharedEntities.Party, Entities.TransportRequest, "receiverPartyId", "taşıma talebi (alıcı)"),
        new(SharedEntities.Party, Entities.Shipment, "customerPartyId", "sevkiyat (müşteri)"),
        new(SharedEntities.Party, Entities.Shipment, "senderPartyId", "sevkiyat (gönderen)"),
        new(SharedEntities.Party, Entities.Shipment, "receiverPartyId", "sevkiyat (alıcı)"),
        new(SharedEntities.Party, Entities.Trip, "carrierPartyId", "sefer (taşıyıcı)"),
        new(SharedEntities.Party, Entities.TripExpense, "supplierPartyId", "sefer masrafı (tedarikçi)"),
    ];

    /// <summary>Sefer numarası ortak belge serisinden verilir (ADR-0049): <c>SF-yıl-sıra</c>, her yıl 1'den başlar.</summary>
    public const string TripNumberSeries = "logistics.trip";

    IReadOnlyList<Modulix.Core.Contracts.Numbering.NumberSeriesDefinition> IModule.NumberSeries { get; } =
    [
        new(TripNumberSeries, "Sefer", TripRecordStore.NumberPrefix),
    ];

    /// <summary>Sürücü yetkinlikleri (ehliyet, SRC, psikoteknik...) Core süreli belgesidir (ADR-0038 K2, K3); sürücü kartının "Belgeler" bölümünde yönetilir.</summary>
    IReadOnlyList<CredentialOwner> IModule.CredentialOwners { get; } =
    [
        new(Entities.Driver, CredentialCategories.Driver, "Sürücü", Permissions.DriversRead),
    ];

    /// <summary>Sürücü belgelerinin hazır türleri Core'un süreli belge türü listesine eklenir (H2): sektör sözlüğü Core'da değil, sürücünün sahibi modüldedir.</summary>
    IReadOnlyList<ChoiceValueContribution> IModule.ChoiceValueContributions { get; } =
    [
        new(CredentialEntities.TypeList,
        [
            new("DrivingLicense", "Sürücü belgesi (ehliyet)", CredentialCategories.Driver),
            new("Src", "SRC belgesi", CredentialCategories.Driver),
            new("Psychotechnical", "Psikoteknik belgesi", CredentialCategories.Driver),
            new("AdrCertificate", "ADR sertifikası", CredentialCategories.Driver),
            new("TachographCard", "Takograf sürücü kartı", CredentialCategories.Driver),
        ]),
    ];

    /// <summary>Sürücü formunun varsayılan düzeni; firma Form tasarımı ekranından özelleştirir (ADR-0021).</summary>
    IReadOnlyList<FormDefinition> IModule.Forms => LogisticsForms.All;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<ILogisticsPolicyProvider, LogisticsPolicyProvider>();
        services.AddScoped<LogisticsWorkflowGate>();
        services.AddScoped<LogisticsStoreContext>();
        services.AddScoped<Modulix.Modules.Fleet.Contracts.IVehicleDriverAccess, VehicleDriverAccess>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, TransportRequestTimelineSource>();
        services.AddScoped<Modulix.Modules.Crm.Contracts.Timeline.ICustomerTimelineSource, ShipmentTimelineSource>();
        services.AddScoped<IRecordStore, DriverRecordStore>();
        services.AddScoped<IRecordStore, CarrierTermsRecordStore>();
        services.AddScoped<IRecordStore, LaneRecordStore>();
        services.AddScoped<IRecordStore, LaneRateRecordStore>();
        services.AddScoped<Lanes.ILaneMargin, Lanes.LaneMarginService>();
        services.AddScoped<Profitability.ITripProfitability, Profitability.TripProfitabilityService>();
        services.AddScoped<Customers.ICustomerShipmentSummary, Customers.CustomerShipmentSummaryService>();
        services.AddScoped<IRecordStore, TransportRequestRecordStore>();
        services.AddScoped<IRecordStore, ShipmentRecordStore>();
        services.AddScoped<IRecordStore, TripRecordStore>();
        services.AddScoped<IRecordStore, TripStopRecordStore>();
        services.AddScoped<IRecordStore, DeliveryProofRecordStore>();
        services.AddLogisticsTrackingRateLimit();
        services.AddScoped<TrackingLinkWriteSlot>();
        services.AddScoped<IRecordStore, TrackingLinkRecordStore>();
        services.AddScoped<Lifecycle.ITrackingLinks, Lifecycle.TrackingLinks>();
        services.AddScoped<Lifecycle.ITrackingPortal, Lifecycle.TrackingPortal>();
        services.AddScoped<LogisticsTrackingAnchor>();
        services.AddScoped<LogisticsTrackingNotifier>();
        services.AddScoped<IRecordStore, TripExpenseRecordStore>();
        services.AddScoped<Lifecycle.IShipmentDelivery, Lifecycle.ShipmentDelivery>();
        services.AddScoped<Lifecycle.ITripPlanner, Lifecycle.TripPlanner>();
        services.AddScoped<Lifecycle.ILogisticsWorkflow, Lifecycle.LogisticsWorkflow>();
        services.AddScoped<Lifecycle.ITransportRequestFromQuote, Lifecycle.TransportRequestFromQuote>();
        services.AddScoped<Lifecycle.ITransportRequestFromOrder, Lifecycle.TransportRequestFromOrder>();
        services.AddScoped<Dashboard.ILogisticsDashboard, Dashboard.LogisticsDashboardService>();
        services.AddScoped<LogisticsAutomationRecordSource>();
    }
}
