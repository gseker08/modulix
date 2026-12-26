using Modulix.Core.Contracts.Tenancy;

namespace Modulix.Modules.Logistics.Domain;

/// <summary>
/// Lojistik tablolarının ortak tabanı. Tenant verisidir (<see cref="ITenantEntity"/>): sorgu filtresi ve Row-Level Security uygulanır.
/// Şirket sınıfı alt tabanlardadır: <see cref="LogisticsEntity"/> şirketler arasında ortak, <see cref="LogisticsCompanyEntity"/> şirket kapsamlı kayıttır.
/// </summary>
public abstract class LogisticsEntityBase : ITenantEntity
{
    /// <summary>Para birimi kodu uzunluğu (ISO 4217).</summary>
    public const int CurrencyLength = 3;
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    protected LogisticsEntityBase()
    {
        Id = Guid.CreateVersion7();
        CreatedAt = DateTimeOffset.UtcNow;
        UpdatedAt = CreatedAt;
        Version = 1;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public DateTimeOffset CreatedAt { get; internal set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Her değişiklikte artar; eşzamanlı güncellemeleri yakalamak için kullanılır (409).</summary>
    public long Version { get; private set; }

    /// <summary>Firmanın tanımladığı özel alanların değerleri (Y9a), JSON nesnesi; boşsa null.</summary>
    public string? CustomFields { get; internal set; }

    internal void Touch()
    {
        UpdatedAt = DateTimeOffset.UtcNow;
        Version++;
    }
}

/// <summary>
/// Şirketler arasında ortak lojistik kaydı (<see cref="ICompanyShared"/>, ADR-0038 bölüm 3): sürücü, güzergâh, güzergâh tarifesi ve taşıyıcı koşulu
/// (ana veri ve ortak kaynak).
/// </summary>
public abstract class LogisticsEntity : LogisticsEntityBase, ICompanyShared;

/// <summary>
/// Bir işletici şirkete ait lojistik kaydı (<see cref="ICompanyScoped"/>, ADR-0008, ADR-0038 bölüm 3): talep, sevkiyat, sefer, durak, teslim kanıtı ve
/// sefer masrafı. Yalnızca o şirkete erişimi olan kullanıcı görür ve yazar; şirket oluştururken belirlenir, sonra değişmez (boru hattı denetler).
/// Durak, kanıt ve masraf şirketini bağlı olduğu seferden ya da sevkiyattan devralır (istemciden alınmaz).
/// </summary>
public abstract class LogisticsCompanyEntity : LogisticsEntityBase, ICompanyScoped
{
    /// <summary>Kaydın işletici şirketi; oluştururken belirlenir, sonra değişmez.</summary>
    public Guid CompanyId { get; internal set; }
}

/// <summary>
/// Sürücü kartı (ADR-0038 K2, dilim 3): ayrı bir kişi tablosu değildir; <c>core.Person</c> kaydının lojistik uzantısıdır (ad, telefon ve
/// e-posta kişide). Kadrolu ya da taşeron olur; taşeron sürücüde taşıyıcı firma ("Taşıyıcı" ilişki rolü) zorunludur. Varsayılan araç
/// Filo'dan seçilir (<c>IVehicleDirectory</c>; yalnızca motorlu araç, Filo kapalıysa seçilemez). Yetkinlikler (ehliyet, SRC,
/// psikoteknik) süreli belgedir ve Core belge yeteneğiyle (dilim 2) gelir. Sürücü silinmez, pasife alınır (K12).
/// </summary>
public sealed class Driver : LogisticsEntity
{
    public const int NotesMaxLength = 2000;

    public static class Types
    {
        public const string Employee = "employee";
        public const string Subcontracted = "subcontracted";

        public static IReadOnlyList<string> All { get; } = [Employee, Subcontracted];
    }

    public static class Statuses
    {
        public const string Active = "active";
        public const string OnLeave = "onLeave";
        public const string Passive = "passive";

        public static IReadOnlyList<string> All { get; } = [Active, OnLeave, Passive];
    }

    /// <summary>Sürücünün kişi kaydı; tenant içinde bir kişinin tek sürücü kartı olur.</summary>
    public Guid PersonId { get; internal set; }

    /// <summary>Sürücünün kullanıcı hesabı (isteğe bağlı): tenant'ın etkin üyesi; bir kullanıcı en çok bir sürücü kartına bağlanır.</summary>
    public Guid? UserId { get; set; }

    public string DriverType { get; internal set; } = Types.Employee;

    /// <summary>Taşeron sürücünün çalıştığı taşıyıcı firma; kadrolu sürücüde boştur.</summary>
    public Guid? CarrierPartyId { get; internal set; }

    /// <summary>Genellikle kullandığı araç (Filo); sefer atamasında öneri olarak kullanılır.</summary>
    public Guid? DefaultVehicleId { get; internal set; }

    public string Status { get; internal set; } = Statuses.Active;

    public string? Notes { get; internal set; }
}

/// <summary>
/// Güzergâh (ADR-0038, dilim 2a): bir firmanın (müşteri ya da taşıyıcı) çıkış-varış şehir çifti. Müşteri güzergâhı "bu müşteri buradan
/// buraya yük gönderir", taşıyıcı güzergâhı "bu taşıyıcı buradan buraya taşır" demektir; eşleşme kuralı <see cref="LaneMatch"/>'tedir.
/// Şehir serbest metindir; karşılaştırma anahtarı (<see cref="OriginKey"/>, <see cref="DestinationKey"/>) <see cref="LaneNormalizer"/> ile
/// kayıt sırasında yazılır. Tutar alanı yoktur (tarife sonraki dilimdedir). Mükerrer kontrolü yalnız etkin kayıtlar arasındadır.
/// </summary>
public sealed class Lane : LogisticsEntity
{
    public const string CustomerRole = "customer";
    public const string CarrierRole = "carrier";
    public static readonly IReadOnlyList<string> Roles = [CustomerRole, CarrierRole];

    public const int CityMaxLength = 100;
    public const int CountryLength = 2;
    public const int VehicleTypeMaxLength = 100;
    public const int FrequencyMaxLength = 100;
    public const int NotesMaxLength = 2000;
    public const int RoleMaxLength = 20;
    public const int TransportModeMaxLength = 50;

    /// <summary>Güzergâhın sahibi firma (<c>core.Party</c>); yalnız oluştururken seçilir.</summary>
    public Guid PartyId { get; internal set; }

    /// <summary><see cref="CustomerRole"/> ya da <see cref="CarrierRole"/>; oluşturulduktan sonra değişmez.</summary>
    public string Role { get; internal set; } = string.Empty;

    public string OriginCity { get; internal set; } = string.Empty;

    public string OriginCountry { get; internal set; } = string.Empty;

    /// <summary>Çıkış şehrinin karşılaştırma anahtarı (kalıcı; <see cref="LaneNormalizer.Key"/>).</summary>
    public string OriginKey { get; internal set; } = string.Empty;

    public string DestinationCity { get; internal set; } = string.Empty;

    public string DestinationCountry { get; internal set; } = string.Empty;

    public string DestinationKey { get; internal set; } = string.Empty;

    /// <summary>Taşıma türü (<c>logistics.transport-mode</c> listesi); boşsa "herhangi".</summary>
    public string? TransportModeKey { get; internal set; }

    public string? VehicleType { get; internal set; }

    public string? Frequency { get; internal set; }

    public string? Notes { get; internal set; }

    /// <summary>Pasif güzergâh mükerrer denetimine ve eşleşmeye girmez.</summary>
    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// Güzergâh tarifesi (ADR-0038, dilim 3): güzergâha bağlı tutar. Türü güzergâhın rolünden gelir (müşteri güzergâhı = satış, taşıyıcı güzergâhı =
/// maliyet); ayrı tür alanı yoktur. Aynı güzergâhın etkin tarifelerinin geçerlilik aralıkları çakışamaz. Tutar hassas alandır (navlun izni).
/// </summary>
public sealed class LaneRate : LogisticsEntity
{
    public const int UnitMaxLength = 10;
    public const int NotesMaxLength = 2000;

    /// <summary>Tarifenin bağlı olduğu güzergâh; yalnız oluştururken seçilir.</summary>
    public Guid LaneId { get; internal set; }

    public DateOnly ValidFrom { get; internal set; }

    /// <summary>Boşsa süresiz.</summary>
    public DateOnly? ValidTo { get; internal set; }

    /// <summary>ISO 4217 para birimi (büyük harf).</summary>
    public string Currency { get; internal set; } = string.Empty;

    public decimal Amount { get; internal set; }

    /// <summary><see cref="Modulix.Shared.Logistics.LaneRateUnits"/> anahtarı (trip, ton, pallet).</summary>
    public string Unit { get; internal set; } = string.Empty;

    /// <summary>Pasif tarife çakışma denetimine ve marj hesabına girmez.</summary>
    public bool IsActive { get; internal set; } = true;

    public string? Notes { get; internal set; }
}

/// <summary>
/// Taşıyıcı anlaşması (ADR-0038 K4, dilim 3b): taşeron taşıyıcıyla yapılan çalışma koşulu. Taşıyıcının kimliği <c>core.Party</c>'dir
/// ("Taşıyıcı" ilişki rolü); bu kayıt yalnızca ilişkinin koşulunu (geçerlilik, para birimi, ödeme vadesi, ücret açıklaması, performans
/// notu) tutar. Aynı taşıyıcının etkin anlaşmalarının geçerlilik aralıkları çakışamaz: bir günde tek geçerli anlaşma olur. Tarife ve
/// hakediş hesabı sonraki dilimlerdedir (Ç18a.2, dilim 7); ücret bugün açıklama olarak girilir.
/// </summary>
public sealed class CarrierTerms : LogisticsEntity
{
    public const int TitleMaxLength = 200;
    public const int AgreementNoMaxLength = 50;
    public const int TextMaxLength = 2000;
    public const int MaxPaymentTermDays = 365;

    public Guid CarrierPartyId { get; internal set; }

    /// <summary>Anlaşmanın adı (ör. "2026 yurt içi parsiyel").</summary>
    public string Title { get; internal set; } = string.Empty;

    /// <summary>Sözleşme / anlaşma numarası; verilirse taşıyıcı içinde benzersiz.</summary>
    public string? AgreementNo { get; internal set; }

    public DateOnly ValidFrom { get; internal set; }

    /// <summary>Boşsa süresiz.</summary>
    public DateOnly? ValidTo { get; internal set; }

    /// <summary>ISO 4217 para birimi (ör. TRY, EUR).</summary>
    public string Currency { get; internal set; } = "TRY";

    /// <summary>Hakediş ödeme vadesi (gün).</summary>
    public int? PaymentTermDays { get; internal set; }

    /// <summary>Ücret anlaşmasının açıklaması (tarife altyapısı gelene kadar serbest metin).</summary>
    public string? RateNote { get; internal set; }

    /// <summary>Performans ve kalite notu (gecikme, hasar, iletişim).</summary>
    public string? PerformanceNote { get; internal set; }

    /// <summary>Pasif anlaşma çakışma denetimine girmez ve "geçerli" sayılmaz.</summary>
    public bool IsActive { get; internal set; } = true;
}

/// <summary>
/// Taşıma talebi ve sevkiyatın ortak yük ve güzergâh alanları (ADR-0038 K5, K6): gönderen ve alıcı firma, yükleme ve boşaltma yeri, tarih penceresi,
/// yük tanımı ve ölçüleri, taşıma türü (Y9b; kod yalnızca kategoriye bakar: komple / parsiyel). Adres bugün metindir; durak adresi lookup'ı (ADR-0016)
/// sefer diliminde gelir.
/// </summary>
public abstract class CargoEntity : LogisticsCompanyEntity
{
    /// <summary>
    /// Kaydın sorumlusu (kullanıcı). Verilmezse oluşturan etkin üyedir; onayla doğan sevkiyat talebin sorumlusunu devralır. Boş olabilir
    /// (sistem oluşturması, oluşturanı bilinmeyen eski kayıt).
    /// </summary>
    public Guid? OwnerId { get; internal set; }

    public const int CityMaxLength = 100;
    public const int CountryLength = 2;

    /// <summary>Ülke gönderilmediğinde ve firma ayarı yokken kullanılan ülke (ADR-0043 K2); sütun varsayılanı da budur (geriye uyumlu geçiş).</summary>
    public const string DefaultCountry = "TR";
    public const int AddressMaxLength = 500;
    public const int TextMaxLength = 2000;
    public const int ReasonMaxLength = 500;

    /// <summary>Taşımayı isteyen ve navlunu ödeyen müşteri firma.</summary>
    public Guid CustomerPartyId { get; internal set; }

    public Guid? SenderPartyId { get; internal set; }

    public Guid? ReceiverPartyId { get; internal set; }

    public string TransportModeKey { get; internal set; } = string.Empty;

    public string PickupCity { get; internal set; } = string.Empty;

    /// <summary>Yükleme yerinin ülkesi: ISO 3166-1 alfa-2, büyük harf (ADR-0043 K1). Gönderilmezse firmanın varsayılan ülkesi.</summary>
    public string PickupCountry { get; internal set; } = DefaultCountry;

    public string? PickupAddress { get; internal set; }

    public string DeliveryCity { get; internal set; } = string.Empty;

    /// <summary>Teslim yerinin ülkesi: ISO 3166-1 alfa-2, büyük harf (ADR-0043 K1).</summary>
    public string DeliveryCountry { get; internal set; } = DefaultCountry;

    public string? DeliveryAddress { get; internal set; }

    /// <summary>En erken yükleme günü.</summary>
    public DateOnly PickupDate { get; internal set; }

    /// <summary>En geç teslim günü; boşsa belirtilmedi.</summary>
    public DateOnly? DeliveryBy { get; internal set; }

    public string CargoDescription { get; internal set; } = string.Empty;

    public decimal? WeightKg { get; internal set; }

    public decimal? VolumeM3 { get; internal set; }

    public int? PalletCount { get; internal set; }

    public decimal? LoadingMeters { get; internal set; }

    /// <summary>Tehlikeli madde (ADR) yükü; araç ve sürücü uygunluğu sefer atamasında denetlenir (dilim 5).</summary>
    public bool Hazardous { get; internal set; }

    public string? Notes { get; internal set; }

    /// <summary>Durum yalnızca iş akışı komutuyla değişir (K7); genel kayıt güncellemesi yazamaz.</summary>
    public string Status { get; internal set; } = string.Empty;

    /// <summary>Son geçişin gerekçesi (ret, iptal).</summary>
    public string? StatusReason { get; internal set; }
}

/// <summary>
/// Taşıma talebi (ADR-0038 K6): müşterinin taşıma isteği; elle ya da API'den açılır (teklif ve sipariş teslimatı köprüleriyle de). Onay iş akışından
/// geçer: Yeni → Onaylandı (aynı işlemde sevkiyat açılır) / Reddedildi (gerekçeli); yeni talep iptal edilebilir. Silinmez (K12).
/// </summary>
public sealed class TransportRequest : CargoEntity
{
    public const int ExternalRefMaxLength = 100;

    public static class Statuses
    {
        public const string New = "new";
        public const string Approved = "approved";
        public const string Rejected = "rejected";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [New, Approved, Rejected, Cancelled];
    }

    public static class Sources
    {
        public const string Manual = "manual";
        public const string Api = "api";

        /// <summary>Kabul edilmiş CRM teklifinden açılan talep; yalnızca köprü servisi yazar, <c>ExternalRef</c> = <c>{quoteId:N}/{istekAnahtarı}</c>.</summary>
        public const string Quote = "quote";

        /// <summary>Sipariş teslimatından açılan talep; yalnızca köprü servisi yazar, <c>ExternalRef</c> = <c>{orderId:N}/{deliveryId:N}/{ek:N}</c>.</summary>
        public const string Order = "order";

        public static IReadOnlyList<string> All { get; } = [Manual, Api, Quote, Order];
    }

    public TransportRequest() => Status = Statuses.New;

    public string Source { get; internal set; } = Sources.Manual;

    /// <summary>Müşterinin ya da kaynak sistemin referansı; verilirse kaynak içinde tekildir (aynı talep iki kez açılmaz).</summary>
    public string? ExternalRef { get; internal set; }

    /// <summary>Onaylanınca açılan sevkiyat.</summary>
    public Guid? ShipmentId { get; internal set; }

    /// <summary>Talebin Yeni durumundan çıktığı ilk geçişin anı (onay, ret ya da iptal); istemci yazamaz.</summary>
    public DateTimeOffset? RespondedAt { get; internal set; }
}

/// <summary>
/// Sevkiyat (ADR-0038 K5, K7): onaylanan talepten doğan müşteri yükü. Durumlar iş akışı komutuyla ilerler: Planlama bekliyor → Planlandı →
/// Yükleniyor → Yolda; teslim (Teslim edildi / Kısmi / Başarısız) yalnızca teslim komutuyla gelir (dilim 6). İptal teslimden önce ve gerekçeyle.
/// Planlama sefer atamasıyla verilir (dilim 5). Silinmez (K12).
/// </summary>
public sealed class Shipment : CargoEntity
{
    public static class Statuses
    {
        public const string Pending = "pending";
        public const string Planned = "planned";
        public const string Loading = "loading";
        public const string InTransit = "inTransit";
        public const string Delivered = "delivered";
        public const string Partial = "partial";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Pending, Planned, Loading, InTransit, Delivered, Partial, Failed, Cancelled];
    }

    public Shipment() => Status = Statuses.Pending;

    /// <summary>
    /// Müşteriye uygulanan navlun (taşıma bedeli; ADR-0038 K11, dilim 7a). Operasyon değeridir, gelir ya da fatura değildir; talepte tutulmaz
    /// (onayda kopyalanırsa yetkisiz onaylayanda kaybolurdu), sevkiyatta girilir. Hassas alandır (<c>logistics.freight.read</c>).
    /// </summary>
    public decimal? FreightAmount { get; internal set; }

    /// <summary>Navlunun para birimi (ISO 4217, üç harf); tutar varsa zorunludur.</summary>
    public string? FreightCurrency { get; internal set; }

    /// <summary>Kaynak taşıma talebi; her talepten en çok bir sevkiyat.</summary>
    public Guid RequestId { get; internal set; }

    /// <summary>Sevkiyatın atandığı sefer (atamayla "Planlandı" olur; çıkarılınca boşalır ve "Planlama bekliyor"a döner).</summary>
    public Guid? TripId { get; internal set; }
}

/// <summary>
/// Sefer (ADR-0038 K5, dilim 5): bir aracın (çekici/kamyon, isteğe bağlı dorse) bir ya da iki sürücüyle yaptığı yolculuk; sıralı durak zinciridir
/// (<see cref="TripStop"/>). Komple taşıma iki duraklı, parsiyel çok duraklı seferdir; ayrı model yoktur. Taşeron seferde taşıyıcı firma seçilir,
/// araç ve sürücü isteğe bağlıdır. Numara sunucuda verilir (SF-yıl-sıra; belge serisi Ç8.1 gelince ona taşınır). Durum yalnızca iş akışı
/// komutuyla değişir: Planlanıyor → Hazır (uygunluk denetimi geçince) → Yolda → Tamamlandı; İptal yoldan önce ve gerekçeli. Silinmez (K12).
/// </summary>
public sealed class Trip : LogisticsCompanyEntity
{
    /// <summary>Seferin sorumlusu (kullanıcı); sürücüden ayrıdır. Verilmezse oluşturan etkin üyedir; boş olabilir.</summary>
    public Guid? OwnerId { get; internal set; }

    public const int NumberMaxLength = 30;
    public const int TextMaxLength = 2000;
    public const int ReasonMaxLength = 2000;

    public static class Statuses
    {
        public const string Planning = "planning";
        public const string Ready = "ready";
        public const string InProgress = "inProgress";
        public const string Completed = "completed";
        public const string Cancelled = "cancelled";

        public static IReadOnlyList<string> All { get; } = [Planning, Ready, InProgress, Completed, Cancelled];
    }

    public Trip() => Status = Statuses.Planning;

    /// <summary>Tenant içinde tekil sefer numarası (SF-2026-00001).</summary>
    public string Number { get; internal set; } = string.Empty;

    public DateOnly PlannedStart { get; internal set; }

    /// <summary>Planlanan dönüş/bitiş günü; boşsa tek günlük sefer sayılır.</summary>
    public DateOnly? PlannedEnd { get; internal set; }

    /// <summary>Motorlu araç (Filo; çekici, kamyon, panelvan).</summary>
    public Guid? VehicleId { get; internal set; }

    /// <summary>Dorse/römork (Filo; çekilen araç).</summary>
    public Guid? TrailerId { get; internal set; }

    public Guid? DriverId { get; internal set; }

    /// <summary>İkinci sürücü (çift sürücülü uzun yol; ADR-0038 bölüm 9 madde 2).</summary>
    public Guid? CoDriverId { get; internal set; }

    /// <summary>Taşeron seferde taşıyıcı firma ("Taşıyıcı" ilişki rolü).</summary>
    public Guid? CarrierPartyId { get; internal set; }

    /// <summary>
    /// Taşeron seferde taşıyıcıya ödenecek hakediş (ADR-0038 K11, dilim 7a): anlaşmalı tutar, tarife hesabı değil. Yalnızca taşıyıcı seçiliyken
    /// girilir. Hassas alandır (<c>logistics.freight.read</c>).
    /// </summary>
    public decimal? SettlementAmount { get; internal set; }

    /// <summary>Hakedişin para birimi (ISO 4217, üç harf); tutar varsa zorunludur.</summary>
    public string? SettlementCurrency { get; internal set; }

    /// <summary>
    /// Kârlılık raporunda bu seferin ortak maliyetinin dağıtım tipi (<see cref="CostAllocations"/>); boşsa firma ayarı uygulanır.
    /// </summary>
    public string? CostAllocation { get; internal set; }

    public string? Notes { get; internal set; }

    /// <summary>Durum yalnızca iş akışı komutuyla değişir (K7).</summary>
    public string Status { get; internal set; }

    /// <summary>Son geçişin notu: iptal gerekçesi ya da onaylanan uygunluk uyarıları.</summary>
    public string? StatusReason { get; internal set; }
}

/// <summary>
/// Sefer durağı (ADR-0038 K5): sıra, tür (yükleme, boşaltma, sınır/gümrük, mola, boş dönüş), şehir ve adres, planlanan ve gerçekleşen varış.
/// Sıra sefer içinde tekildir; araya durak eklemek için onar onar artar (10, 20, 30). Sevkiyat atanınca yükleme ve boşaltma durakları sevkiyatın
/// güzergâhından açılır ve sevkiyata bağlanır; bu duraklar sevkiyat çıkarılınca kalkar. Plan yalnızca sefer planlanırken değişir; varış saati
/// sefer yoldayken girilir.
/// </summary>
public sealed class TripStop : LogisticsCompanyEntity
{
    public const int MaxSequence = 9999;
    public const int SequenceStep = 10;

    public static class Types
    {
        public const string Loading = "loading";
        public const string Unloading = "unloading";
        public const string Border = "border";
        public const string Rest = "rest";
        public const string EmptyReturn = "emptyReturn";

        public static IReadOnlyList<string> All { get; } = [Loading, Unloading, Border, Rest, EmptyReturn];
    }

    public Guid TripId { get; internal set; }

    public int Sequence { get; internal set; }

    public string StopType { get; internal set; } = Types.Loading;

    public string City { get; internal set; } = string.Empty;

    public string? Address { get; internal set; }

    public DateTimeOffset? PlannedAt { get; internal set; }

    /// <summary>Gerçekleşen varış (sefer yoldayken girilir); bütün duraklarda dolmadan sefer tamamlanmaz.</summary>
    public DateTimeOffset? ArrivedAt { get; internal set; }

    /// <summary>Durağın yükü (sevkiyat atamasıyla açılan yükleme/boşaltma durağı); elle eklenen durakta boş.</summary>
    public Guid? ShipmentId { get; internal set; }

    public string? Notes { get; internal set; }
}

/// <summary>
/// Teslim kanıtı (ADR-0038 K8, dilim 6): bir sevkiyatın teslim komutuyla yazılan <b>değişmez</b> kaydı. Sonuç (teslim, kısmi, başarısız), teslim alan,
/// sunucu zamanı, hasar ve eksik işareti, başarısız teslimin nedeni ve notu taşır. Fotoğraf ve imza dosyaları kayda Core dosya deposuyla
/// eklenir (<c>IFileStore</c>). Kayıt güncellenmez ve silinmez; düzeltme yeni kanıtla yapılır. Genel uçtan oluşturulamaz.
/// </summary>
public sealed class DeliveryProof : LogisticsCompanyEntity
{
    public const int ReceivedByMaxLength = 200;
    public const int TextMaxLength = 2000;

    public static class Outcomes
    {
        public const string Delivered = "delivered";
        public const string Partial = "partial";
        public const string Failed = "failed";

        public static IReadOnlyList<string> All { get; } = [Delivered, Partial, Failed];
    }

    public Guid ShipmentId { get; internal set; }

    public string Outcome { get; internal set; } = Outcomes.Delivered;

    /// <summary>Teslim alanın adı (teslim ve kısmi teslimde zorunlu).</summary>
    public string? ReceivedBy { get; internal set; }

    /// <summary>Teslimin kaydedildiği an; sunucu zamanıdır, istemciden gelmez.</summary>
    public DateTimeOffset ReceivedAt { get; internal set; }

    /// <summary>Teslimde hasar görüldü.</summary>
    public bool Damaged { get; internal set; }

    /// <summary>Teslimde eksik çıktı.</summary>
    public bool Shortage { get; internal set; }

    /// <summary>Başarısız teslimin nedeni (başarısızda zorunlu).</summary>
    public string? FailureReason { get; internal set; }

    public string? Notes { get; internal set; }
}

/// <summary>
/// Sefer masrafı (ADR-0038 K10, dilim 8): seferde yapılan harcama (yakıt, geçiş ücreti, harcırah, trafik cezası, diğer). Operasyon kaydıdır;
/// ödeme, kasa ve banka finans işidir ve burada yoktur. Tür firmanın seçim listesindendir (Y9b <c>logistics.expense-kind</c>), kod türün
/// adına değil <b>kategorisine</b> bakar: yakıt kategorisi litre ve kilometre alanlarını taşır (araç yakıt raporu buradan türetilir, ayrı defter
/// yoktur), cezada sürücüye rücu yalnızca bilgi bayrağıdır ve borç kaydı üretmez. Tutar KDV dahil toplamdır; KDV tutarı içindeki paydır.
/// Durum Beklemede → Onaylandı / Reddedildi; yalnızca beklemedeki masraf düzenlenir, onay ve ret iş akışı komutudur. Silinmez (K12): yanlış
/// masraf reddedilir. Makbuz ve fiş kayda Core dosya deposuyla eklenir. Onaysız masraf kârlılığa girmez (dilim 9).
/// </summary>
public sealed class TripExpense : LogisticsCompanyEntity
{
    public const int DescriptionMaxLength = 200;
    public const int DocumentNoMaxLength = 50;
    public const int ReasonMaxLength = 2000;
    public const int MaxOdometerKm = 9_999_999;
    public const decimal MaxLiters = 999_999.999m;

    public static class Statuses
    {
        public const string Pending = "pending";
        public const string Approved = "approved";
        public const string Rejected = "rejected";

        public static IReadOnlyList<string> All { get; } = [Pending, Approved, Rejected];
    }

    public TripExpense() => Status = Statuses.Pending;

    public Guid TripId { get; internal set; }

    /// <summary>Masraf türü (Y9b seçim listesi <c>logistics.expense-kind</c>).</summary>
    public string KindKey { get; internal set; } = string.Empty;

    /// <summary>Kısa açıklama (ör. "Gebze–Orhangazi köprü geçişi"); onay isteğinde kaydın adı olarak görünür.</summary>
    public string Description { get; internal set; } = string.Empty;

    public DateOnly ExpenseDate { get; internal set; }

    /// <summary>KDV dahil toplam tutar; sıfırdan büyüktür.</summary>
    public decimal Amount { get; internal set; }

    /// <summary>ISO 4217, üç harf.</summary>
    public string Currency { get; internal set; } = string.Empty;

    /// <summary>Tutarın içindeki KDV payı; tutarı aşamaz.</summary>
    public decimal? VatAmount { get; internal set; }

    /// <summary>Tedarikçi (yakıt istasyonu, otoyol işletmesi...): <c>core.Party</c> kaydı; boş olabilir (nakit harcırah).</summary>
    public Guid? SupplierPartyId { get; internal set; }

    /// <summary>Fiş ya da fatura numarası (isteğe bağlı); dosya eki makbuzun görüntüsüdür, bu alan numarasıdır.</summary>
    public string? DocumentNo { get; internal set; }

    /// <summary>Yakıt kategorisinde alınan litre (zorunlu); diğer kategorilerde boştur.</summary>
    public decimal? Liters { get; internal set; }

    /// <summary>Yakıt kategorisinde yakıt alımındaki kilometre sayacı (isteğe bağlı); diğer kategorilerde boştur.</summary>
    public int? OdometerKm { get; internal set; }

    /// <summary>Trafik cezası sürücüye rücu edilecek mi (yalnızca bilgi; borç kaydı üretmez). Yalnızca ceza kategorisinde işaretlenir.</summary>
    public bool ChargeToDriver { get; internal set; }

    /// <summary>Durum yalnızca iş akışı komutuyla değişir (onay, ret).</summary>
    public string Status { get; internal set; }

    /// <summary>Son kararın gerekçesi (ret gerekçesi).</summary>
    public string? StatusReason { get; internal set; }
}
