using Modulix.Shared.Records;

namespace Modulix.Shared.Logistics;

/// <summary>
/// Lojistik modülünün izin, kayıt türü ve lookup anahtarları (arayüz için); sunucudaki <c>LogisticsModule</c> ile aynıdır (birim testle
/// denetlenir). Sürücü kartları genel kayıt uçlarından (<c>/api/records/logistics.driver</c>) okunur ve yazılır; sürücünün adı ve telefonu
/// ortak kişi kaydındadır (<c>/api/records/core.person</c>).
/// </summary>
public static class LogisticsAccess
{
    public const string ModuleKey = "logistics";

    public const string DriversRead = "logistics.drivers.read";
    public const string DriversWrite = "logistics.drivers.write";
    public const string CarriersRead = "logistics.carriers.read";
    public const string CarriersWrite = "logistics.carriers.write";
    public const string LanesRead = "logistics.lanes.read";
    public const string LanesWrite = "logistics.lanes.write";
    public const string RatesRead = "logistics.rates.read";
    public const string RatesWrite = "logistics.rates.write";

    public const string DriverEntityKey = "logistics.driver";
    public const string CarrierTermsEntityKey = "logistics.carrier-terms";
    public const string LaneEntityKey = "logistics.lane";
    public const string LaneRateEntityKey = "logistics.lane-rate";

    public const string DriverPersonLookup = "logistics.driver.person";
    public const string DriverCarrierLookup = "logistics.driver.carrier";
    public const string DriverVehicleLookup = "logistics.driver.vehicle";
    public const string DriverUserLookup = "logistics.driver.user";
    public const string RequestOwnerLookup = "logistics.transport-request.owner";
    public const string ShipmentOwnerLookup = "logistics.shipment.owner";
    public const string TripOwnerLookup = "logistics.trip.owner";
    public const string TermsCarrierLookup = "logistics.carrier-terms.carrier";
    public const string LaneParty = "logistics.lane.party";

    public const string RequestsRead = "logistics.requests.read";
    public const string RequestsWrite = "logistics.requests.write";
    public const string RequestsApprove = "logistics.requests.approve";
    public const string ShipmentsRead = "logistics.shipments.read";
    public const string ShipmentsWrite = "logistics.shipments.write";
    public const string FreightRead = "logistics.freight.read";
    public const string PlacesWrite = "logistics.places.write";

    public const string TransportRequestEntityKey = "logistics.transport-request";
    public const string ShipmentEntityKey = "logistics.shipment";

    public const string TransportModeList = "logistics.transport-mode";

    /// <summary>Yer defteri (ADR-0045): Core ortak kaydı <c>core.place</c> ve tür listesi <c>core.place-kind</c>.</summary>
    public const string PlaceEntityKey = "core.place";
    public const string PlaceKindList = "core.place-kind";

    public const string RequestCustomerLookup = "logistics.transport-request.customer";
    public const string RequestSenderLookup = "logistics.transport-request.sender";
    public const string RequestReceiverLookup = "logistics.transport-request.receiver";
    public const string ShipmentCustomerLookup = "logistics.shipment.customer";
    public const string ShipmentSenderLookup = "logistics.shipment.sender";
    public const string ShipmentReceiverLookup = "logistics.shipment.receiver";

    /// <summary>Talep durumları (sabit; sunucudaki <c>TransportRequest.Statuses</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> RequestStatuses { get; } =
    [
        ("new", "Yeni"),
        ("approved", "Onaylandı"),
        ("rejected", "Reddedildi"),
        ("cancelled", "İptal edildi"),
    ];

    /// <summary>Sevkiyat durumları (sabit; sunucudaki <c>Shipment.Statuses</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> ShipmentStatuses { get; } =
    [
        ("pending", "Planlama bekliyor"),
        ("planned", "Planlandı"),
        ("loading", "Yükleniyor"),
        ("inTransit", "Yolda"),
        ("delivered", "Teslim edildi"),
        ("partial", "Kısmi teslim"),
        ("failed", "Teslim edilemedi"),
        ("cancelled", "İptal edildi"),
    ];

    public const string TripsRead = "logistics.trips.read";
    public const string TripsWrite = "logistics.trips.write";

    /// <summary>Panoyu açmak için bunlardan biri yeter; her bölüm kendi okuma iznine bağlıdır.</summary>
    public static IReadOnlyList<string> DashboardAny { get; } = [RequestsRead, ShipmentsRead, TripsRead, DriversRead];

    /// <summary>Yer defterini okuyan izinler (ADR-0045 K7): talep, sevkiyat ya da sefer okuma izni yeter; yazmak için <see cref="PlacesWrite"/>.</summary>
    public static IReadOnlyList<string> PlacesReadAny { get; } = [RequestsRead, ShipmentsRead, TripsRead];

    public const string TripEntityKey = "logistics.trip";
    public const string TripStopEntityKey = "logistics.trip-stop";
    public const string DeliveryProofEntityKey = "logistics.delivery-proof";

    public const string ExpensesRead = "logistics.expenses.read";
    public const string ExpensesWrite = "logistics.expenses.write";
    public const string ExpensesApprove = "logistics.expenses.approve";

    public const string TripExpenseEntityKey = "logistics.trip-expense";
    public const string ExpenseKindList = "logistics.expense-kind";
    public const string ExpenseSupplierLookup = "logistics.trip-expense.supplier";
    public const string ExpenseTripLookup = "logistics.trip-expense.trip";

    /// <summary>Masraf durumları (sabit; sunucudaki <c>TripExpense.Statuses</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> ExpenseStatuses { get; } =
    [
        ("pending", "Beklemede"),
        ("approved", "Onaylandı"),
        ("rejected", "Reddedildi"),
    ];

    /// <summary>
    /// Masraf düzenlenebilir mi (ADR-0038 bölüm 25): beklemede ya da reddedilmiş masraf ve iptal edilmemiş sefer (masraf kaydının <c>tripCancelled</c>
    /// alanı). Arayüz yalnızca düğmeyi gizler; kararı sunucu verir.
    /// </summary>
    public static bool ExpenseEditable(string? expenseStatus, bool tripCancelled) =>
        expenseStatus is "pending" or "rejected" && !tripCancelled;

    /// <summary>Masrafın makbuzu ve fişi eklenip silinebilir mi (ADR-0038 bölüm 24): kaydın düzenleme kuralıyla aynı (<see cref="ExpenseEditable"/>).</summary>
    public static bool ExpenseFilesWritable(string? expenseStatus, bool tripCancelled) => ExpenseEditable(expenseStatus, tripCancelled);

    /// <summary>
    /// Teslim kanıtının fotoğrafı ve imzası eklenip silinebilir mi (ADR-0038 bölüm 24): sevkiyatın seferi açıkken; sefer tamamlanınca ya da iptal
    /// edilince kanıt donar. Arayüz yalnızca düğmeleri gizler; kararı sunucu verir. Sefer durumu bilinmiyorsa (boş) düğmeler gösterilir.
    /// </summary>
    public static bool ProofFilesWritable(string? tripStatus) => tripStatus is not ("completed" or "cancelled");

    /// <summary>Masraf türü kategorileri (sabit; sunucudaki <c>ExpenseKindCategories</c>): arayüz yakıt alanlarını ve rücu işaretini kategoriye göre gösterir.</summary>
    public const string FuelCategory = "fuel";
    public const string FineCategory = "fine";

    /// <summary>Teslim sonuçları (sabit; sunucudaki <c>DeliveryProof.Outcomes</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> DeliveryOutcomes { get; } =
    [
        ("delivered", "Teslim edildi"),
        ("partial", "Kısmi teslim"),
        ("failed", "Teslim edilemedi"),
    ];

    public const string TripVehicleLookup = "logistics.trip.vehicle";
    public const string TripTrailerLookup = "logistics.trip.trailer";
    public const string TripCarrierLookup = "logistics.trip.carrier";

    /// <summary>Sefer durumları (sabit; sunucudaki <c>Trip.Statuses</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> TripStatuses { get; } =
    [
        ("planning", "Planlanıyor"),
        ("ready", "Hazır"),
        ("inProgress", "Yolda"),
        ("completed", "Tamamlandı"),
        ("cancelled", "İptal edildi"),
    ];

    /// <summary>Durak türleri (sabit; sunucudaki <c>TripStop.Types</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> StopTypes { get; } =
    [
        ("loading", "Yükleme"),
        ("unloading", "Boşaltma"),
        ("border", "Sınır / gümrük"),
        ("rest", "Mola"),
        ("emptyReturn", "Boş dönüş"),
    ];

    public const string Subcontracted = "subcontracted";

    /// <summary>Sürücü tipleri (sabit; sunucudaki <c>Driver.Types</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> DriverTypes { get; } =
    [
        ("employee", "Kadrolu"),
        ("subcontracted", "Taşeron"),
    ];

    /// <summary>Durumlar (sabit; sunucudaki <c>Driver.Statuses</c>).</summary>
    public static IReadOnlyList<(string Key, string Label)> Statuses { get; } =
    [
        ("active", "Etkin"),
        ("onLeave", "İzinde"),
        ("passive", "Pasif"),
    ];
}

/// <summary>
/// Talep ve sevkiyat iş akışı eylemi (ADR-0038 K7): yapılabilir mi, değilse neden; gerekçe ister mi; yıkıcı mı (iptal, ret). Uyarı eylemi engellemez,
/// sonucunu anlatır; arayüz gerekçe ya da onay adımında gösterir (ADR-0038 bölüm 26).
/// </summary>
public sealed record LogisticsActionDto(string Action, string Label, bool Allowed, string? Message, bool RequiresReason, bool Destructive, string? Warning = null);

/// <summary>İş akışı eylemi isteği; sürüm eşzamanlı değişikliği yakalar (409).</summary>
public sealed record RunLogisticsActionRequest(string Action, long Version, string? Reason);

/// <summary>İptal edilen seferin beklemedeki masrafını başka sefere aktarma isteği (ADR-0038 bölüm 28); gerekçe zorunludur.</summary>
public sealed record TransferExpenseRequest(Guid TripId, long Version, string? Reason);

/// <summary>Seferin kârlılık dağıtım tipi (none, freight, weight, equal); boş değer seferin tipini temizler (firma ayarı uygulanır).</summary>
public sealed record SetTripCostAllocationRequest(string? CostAllocation, long Version);

/// <summary>Seferin uygunluk denetimi (ADR-0038 dilim 5): engel varsa plan onaylanmaz; uyarılar onayla birlikte seferde saklanır.</summary>
public sealed record TripCheckDto(bool CanConfirm, IReadOnlyList<TripCheckIssueDto> Issues, TripLoadDto Load);

public sealed record TripCheckIssueDto(string Code, string Message, bool Blocking);

/// <summary>Seferin yükü ve araç + dorse kapasitesi; kapasitesi girilmemiş ölçü boş.</summary>
public sealed record TripLoadDto(
    int ShipmentCount, int StopCount, decimal WeightKg, decimal? PayloadKg, int Pallets, int? PalletCapacity, decimal LoadingMeters, decimal? LoadingMetersCapacity,
    decimal VolumeM3, decimal? VolumeCapacity);

/// <summary>Planlama bekleyen sevkiyatı sefere ekleme isteği.</summary>
public sealed record AssignShipmentRequest(Guid ShipmentId);

/// <summary>
/// Teslim komutu isteği (ADR-0038 K8, dilim 6). <c>Outcome</c>: <c>delivered</c>, <c>partial</c> ya da <c>failed</c>. Teslim ve kısmi teslimde teslim alan,
/// kısmi teslimde açıklama (<c>Notes</c>), başarısız teslimde neden zorunludur. Zaman sunucuda verilir; fotoğraf ve imza kanıt kaydına dosya olarak eklenir.
/// </summary>
public sealed record RecordDeliveryRequest(long Version, string Outcome, string? ReceivedBy, bool Damaged, bool Shortage, string? FailureReason, string? Notes);

/// <summary>Teslim komutunun sonucu: güncel sevkiyat ve yazılan (değişmez) teslim kanıtı.</summary>
public sealed record DeliveryResponse(RecordResponse Shipment, RecordResponse Proof);

/// <summary>
/// Lojistik operasyon panosu (ADR-0038 dilim 9a; <c>GET /api/logistics/dashboard</c>). Bölümler okuma iznine göre gelir: izni olmayan bölüm boştur.
/// Alan adları sunucudaki <c>LogisticsDashboard</c> kaydıyla aynıdır.
/// </summary>
public sealed record LogisticsDashboardDto(
    DateOnly Today,
    DashboardRequestsDto? Requests,
    DashboardShipmentsDto? Shipments,
    DashboardTripsDto? Trips,
    DashboardDeliveriesDto? Deliveries,
    DashboardCredentialsDto? Credentials);

public sealed record DashboardRequestsDto(int Awaiting, int? OldestWaitingDays, int? AvgResponseMinutes = null, int? TargetHours = null, int OverdueAwaiting = 0);

public sealed record DashboardShipmentsDto(
    int Pending, int PickupSoonUnplanned, int Late, int InTransit, IReadOnlyList<DashboardStatusCountDto> ByStatus, IReadOnlyList<DashboardLateShipmentDto> LateItems,
    int International,
    IReadOnlyList<DashboardRouteDto> Routes);

/// <summary>Güzergâh özeti (harita): etkin sevkiyatların yükleme ve teslim şehri (kayıttaki metin), ülkesi (ISO 3166-1 alfa-2) ve sayısı.</summary>
public sealed record DashboardRouteDto(string From, string FromCountry, string To, string ToCountry, int Count);

public sealed record DashboardStatusCountDto(string Status, int Count);

public sealed record DashboardLateShipmentDto(Guid Id, string PickupCity, string DeliveryCity, DateOnly DeliveryBy, string Status, int DaysLate);

public sealed record DashboardTripsDto(int Planning, int Ready, int InProgress, int StartingToday, IReadOnlyList<DashboardTripDto> Active);

public sealed record DashboardTripDto(Guid Id, string Number, string Status, DateOnly PlannedStart, Guid? VehicleId, Guid? TrailerId, int Stops, int Arrived, string? NextCity);

public sealed record DashboardDeliveriesDto(int Delivered, int Partial, int Failed, int Damaged, decimal? SuccessPercent, IReadOnlyList<DashboardDayDto> Days);

public sealed record DashboardDayDto(DateOnly Day, int Delivered, int Partial, int Failed);

public sealed record DashboardCredentialsDto(int Expired, int ExpiringSoon, IReadOnlyList<DashboardCredentialDto> Items);

public sealed record DashboardCredentialDto(Guid DriverId, string DriverName, string TypeLabel, DateOnly ValidTo);

/// <summary>Firma kartındaki müşteri sevkiyat özeti (tutar yok). Bilinmeyen müşteride sayılar 0, diğer alanlar boştur.</summary>
public sealed record CustomerShipmentSummaryDto(
    DateOnly Today,
    int Total,
    int Open,
    int InTransit,
    int Late,
    CustomerLastShipmentDto? Last,
    CustomerDeliverySuccessDto? Delivery,
    CustomerTopRouteDto? TopRoute);

public sealed record CustomerLastShipmentDto(Guid Id, DateOnly PickupDate, string Status);

public sealed record CustomerDeliverySuccessDto(int Delivered, int Partial, int Failed, decimal Percent);

public sealed record CustomerTopRouteDto(string From, string FromCountry, string To, string ToCountry, int Count);
