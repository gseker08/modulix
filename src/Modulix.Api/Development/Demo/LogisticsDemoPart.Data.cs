using static Modulix.Api.Development.Demo.FleetDemoPart;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Lojistik örnek verisinin tabloları: Acme Lojistik (öz mal filo + taşeron) ve Beta Taşımacılık (yalnızca taşeron) senaryoları.
/// Kişiler, adresler, belge numaraları ve tutarlar uydurmadır; güzergâhlar gerçek şehirlerdir. Gün sayıları bugüne görelidir.
/// </summary>
public sealed partial class LogisticsDemoPart
{
    private const string DefaultReceiver = "Depo sorumlusu";

    private sealed record PlaceRow(
        string Name, string Kind, string Country, string City, string? District, string? Address, string? PostalCode, decimal Latitude, decimal Longitude);

    /// <summary>Belge: bugüne göre <see cref="ToInDays"/> gün sonra bitiyor (eksi = süresi dolmuş).</summary>
    private sealed record DriverCredential(string Type, int ToInDays, string? Notes = null, bool Revoked = false, bool Pdf = false);

    private sealed record DriverRow(
        string FirstName, string LastName, string Phone, string City, string DocumentSeed, DriverCredential[] Credentials,
        bool Subcontracted = false, string? Vehicle = null, string Status = "active", string? Notes = null, string? UserKey = null);

    private sealed record CarrierTermsRow(
        string Title, string AgreementNo, int FromDaysAgo, int? ToInDays, string Currency, int PaymentTermDays, string RateNote, string? PerformanceNote,
        bool Active = true);

    /// <summary>Yükleme/teslim noktası; <see cref="Party"/> gönderen ya da alıcı firmadır (ana veride varsa).</summary>
    private sealed record Site(string City, string Country, string Address, string? Party = null);

    /// <summary>
    /// Taşıma talebi. <see cref="Outcome"/>: approve (sevkiyat açılır), reject, cancel ya da new (karar bekliyor).
    /// <see cref="CancelShipment"/> doluysa sevkiyat sefer planından sonra bu gerekçeyle iptal edilir.
    /// </summary>
    private sealed record RequestRow(
        string Ref, string Customer, string Mode, string From, string To, int PickupInDays, int TransitDays, string Cargo, decimal WeightKg,
        decimal VolumeM3, int Pallets, decimal LoadingMeters, string User, string Outcome = "approve", string? Reason = null, decimal? Freight = null,
        string FreightCurrency = "TRY", bool Hazardous = false, string? Notes = null, string? ExternalRef = null, string? CancelShipment = null);

    /// <summary>Seferdeki sevkiyat ve ulaşacağı durum: planned, loading, inTransit, delivered, partial, failed.</summary>
    private sealed record LoadRow(string Ref, string State = "planned");

    private sealed record ExtraStop(string Type, string City, string? Address, int? Sequence = null, string? Notes = null);

    /// <summary><see cref="Stage"/>: planning, ready, inProgress, completed, cancelled.</summary>
    private sealed record TripRow(
        string Code, int StartInDays, int Days, string Stage, string? Driver, LoadRow[] Loads, string? Vehicle = null, string? Trailer = null,
        string? CoDriver = null, bool Subcontracted = false, decimal? Settlement = null, string SettlementCurrency = "TRY", string? Notes = null,
        string? CancelReason = null, ExtraStop[]? Extra = null)
    {
        public ExtraStop[] ExtraStops => Extra ?? [];
    }

    private sealed record DeliveryRow(
        string Ref, string ReceivedBy, bool Damaged = false, bool Shortage = false, string? FailureReason = null, string? Notes = null);

    /// <summary><see cref="Outcome"/>: approve, reject (gerekçeli) ya da pending (onay bekler). Tutar KDV dahildir; KDV payı türüne göre hesaplanır.</summary>
    private sealed record ExpenseRow(
        string Trip, string Kind, string Description, int DayOffset, decimal Amount, string Outcome = "approve", string? Reason = null,
        string? DocumentNo = null, decimal? Liters = null, int? OdometerKm = null, bool ChargeToDriver = false, string Currency = "TRY");

    private sealed record Scenario(
        string PlannerKey, string ApproverKey, string Carrier, string? FuelSupplier, PlaceRow[] Places, DriverRow[] Drivers,
        CarrierTermsRow[] CarrierTerms, RequestRow[] Requests, TripRow[] Trips, DeliveryRow[] Deliveries, ExpenseRow[] Expenses);

    private static readonly Dictionary<string, Site> Sites = new(StringComparer.Ordinal)
    {
        // Acme Lojistik'in müşteri ve teslim noktaları
        ["anka"] = new("İstanbul", "TR", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla", DemoMasterData.AnkaGida),
        ["tuzla-depo"] = new("İstanbul", "TR", "Acme Lojistik Tuzla Serbest Depo, Aydınlı Mah. Lojistik Cad. No: 8, Tuzla"),
        ["gebze-antrepo"] = new("Kocaeli", "TR", "Acme Lojistik Gebze Gümrüklü Antrepo, GEBKİM yolu üzeri, Dilovası"),
        ["bosfor"] = new("Kocaeli", "TR", "GEBKİM OSB Kimya Cad. No: 31, Dilovası", DemoMasterData.BosforKimya),
        ["marmara"] = new("Bursa", "TR", "Nilüfer OSB Mavi Cad. No: 5, Nilüfer", DemoMasterData.MarmaraOtomotiv),
        ["ege"] = new("İzmir", "TR", "Atatürk OSB 10006 Sok. No: 22, Çiğli", DemoMasterData.EgeTekstil),
        ["anadolu"] = new("İstanbul", "TR", "Dudullu OSB 2. Cad. No: 17, Ümraniye", DemoMasterData.AnadoluElektronik),
        ["delta"] = new("Ankara", "TR", "Ostim OSB 1203. Sok. No: 8, Yenimahalle", DemoMasterData.DeltaYapi),
        ["toroslar"] = new("Mersin", "TR", "Halkent Mah. Hal Cad. No: 3, Toroslar", DemoMasterData.ToroslarTarim),
        ["ankara-market"] = new("Ankara", "TR", "Kazan Lojistik Üssü, Saray Mah. 12. Cad. No: 40, Kahramankazan"),
        ["ankara-magaza"] = new("Ankara", "TR", "Ümitköy Cad. No: 112, Çankaya"),
        ["antalya-otel"] = new("Antalya", "TR", "Organize Sanayi Bölgesi 2. Kısım 21. Cad. No: 6, Döşemealtı"),
        ["istanbul-konfeksiyon"] = new("İstanbul", "TR", "Merter Keresteciler Sitesi Fatih Cad. No: 27, Güngören"),
        ["bursa-konfeksiyon"] = new("Bursa", "TR", "Demirtaş OSB Mustafa Karaer Cad. No: 9, Osmangazi"),
        ["mersin-liman"] = new("Mersin", "TR", "Mersin Uluslararası Limanı, A Kapısı, Akdeniz"),
        ["izmir-bayi"] = new("İzmir", "TR", "Kemalpaşa OSB Kuyucak Yolu No: 14, Kemalpaşa"),
        ["konya-plastik"] = new("Konya", "TR", "Konya OSB Büyük Kayacık Mah. 5. Sok. No: 21, Selçuklu"),
        ["eskisehir-plastik"] = new("Eskişehir", "TR", "Eskişehir OSB 14. Cad. No: 3, Odunpazarı"),
        ["bursa-market"] = new("Bursa", "TR", "Görükle Mah. İzmir Yolu Cad. No: 310, Nilüfer"),
        ["istanbul-hal"] = new("İstanbul", "TR", "Bayrampaşa Sebze ve Meyve Hali, C Blok No: 55"),
        ["kayseri-santiye"] = new("Kayseri", "TR", "Erkilet Bulvarı Kentsel Dönüşüm Şantiyesi, Kocasinan"),
        ["adana-fabrika"] = new("Adana", "TR", "Adana Hacı Sabancı OSB Atatürk Bulvarı No: 18, Sarıçam"),
        ["trabzon-market"] = new("Trabzon", "TR", "Arsin OSB 3. Cad. No: 7, Arsin"),
        ["stuttgart"] = new("Stuttgart", "DE", "Mercedesstraße 120, 70372 Stuttgart"),
        ["sofya"] = new("Sofya", "BG", "bul. Botevgradsko shose 247, 1517 Sofia"),

        // Beta Taşımacılık'ın müşteri ve teslim noktaları
        ["karadeniz"] = new("Giresun", "TR", "Teyyaredüzü Mah. Fındık Cad. No: 6, Merkez", DemoMasterData.KaradenizFindik),
        ["celik"] = new("Konya", "TR", "Konya OSB Büyük Kayacık Mah. 101. Cad. No: 4, Selçuklu", DemoMasterData.IcAnadoluCelik),
        ["cam"] = new("Kırklareli", "TR", "Lüleburgaz OSB 3. Sok. No: 11, Lüleburgaz", DemoMasterData.TrakyaCam),
        ["narenciye"] = new("Antalya", "TR", "Hal Kompleksi C Blok No: 18, Kumluca", DemoMasterData.AkdenizNarenciye),
        ["gaziantep-insaat"] = new("Gaziantep", "TR", "Gaziantep OSB 4. Bölge 83409 Cad. No: 12, Şehitkamil"),
        ["istanbul-cam"] = new("İstanbul", "TR", "İkitelli OSB Atatürk Bulvarı No: 64, Başakşehir"),
        ["ankara-hal"] = new("Ankara", "TR", "Ankara Toptancı Hali, 7. Ada No: 22, Yenimahalle"),
        ["hamburg"] = new("Hamburg", "DE", "Am Windhukkai 5, 20457 Hamburg"),
        ["erzurum-celik"] = new("Erzurum", "TR", "Erzurum 1. OSB 5. Sok. No: 9, Aziziye"),
        ["izmir-cam"] = new("İzmir", "TR", "Işıkkent Ayakkabıcılar Sitesi yanı, 5747 Sok. No: 3, Bornova"),
        ["samsun-liman"] = new("Samsun", "TR", "Samsunport Limanı, Liman Cad. No: 1, İlkadım"),
    };

    private static readonly Scenario Acme = new(
        PlannerKey: "burak", ApproverKey: "ayse", Carrier: DemoMasterData.YildizNakliyat, FuelSupplier: DemoMasterData.PetroYakit,
        Places:
        [
            new("Acme Lojistik Tuzla Serbest Depo", "Depot", "TR", "İstanbul", "Tuzla", "Aydınlı Mah. Lojistik Cad. No: 8", "34953", 40.8581m, 29.3317m),
            new("Acme Lojistik Gebze Gümrüklü Antrepo", "Depot", "TR", "Kocaeli", "Dilovası", "GEBKİM yolu üzeri", "41455", 40.7812m, 29.5268m),
            new("Anka Gıda Tuzla Fabrikası", "Factory", "TR", "İstanbul", "Tuzla", "Aydınlı Mah. Sanayi Cad. No: 14", "34953", 40.8544m, 29.3402m),
            new("Marmara Otomotiv Nilüfer Fabrikası", "Factory", "TR", "Bursa", "Nilüfer", "Nilüfer OSB Mavi Cad. No: 5", "16140", 40.2206m, 28.9344m),
            new("Ege Tekstil Çiğli Fabrikası", "Factory", "TR", "İzmir", "Çiğli", "Atatürk OSB 10006 Sok. No: 22", "35620", 38.4831m, 27.0425m),
            new("Ambarlı Limanı", "Port", "TR", "İstanbul", "Beylikdüzü", "Marmara Mah. Liman Cad.", "34524", 40.9667m, 28.6853m),
            new("Mersin Uluslararası Limanı", "Port", "TR", "Mersin", "Akdeniz", "Yeni Mah. 101. Cad.", "33100", 36.8006m, 34.6522m),
            new("Kapıkule Sınır Kapısı", "BorderGate", "TR", "Edirne", "Merkez", "Kapıkule Gümrük Sahası", "22100", 41.7178m, 26.3517m),
            new("Hamzabeyli Sınır Kapısı", "BorderGate", "TR", "Edirne", "Lalapaşa", "Hamzabeyli Gümrük Sahası", "22950", 41.9831m, 26.5936m),
            new("Gebze Gümrük Müdürlüğü", "CustomsOffice", "TR", "Kocaeli", "Gebze", "Tavşanlı Mah. Kömürcüoğlu Cad. No: 2", "41400", 40.7917m, 29.4489m),
            new("Stuttgart Untertürkheim Teslim Deposu", "Depot", "DE", "Stuttgart", "Untertürkheim", "Mercedesstraße 120", "70372", 48.7833m, 9.2333m),
            new("Sofya Lojistik Parkı", "Depot", "BG", "Sofya", "Kremikovtsi", "bul. Botevgradsko shose 247", "1517", 42.7167m, 23.4167m),
        ],
        Drivers:
        [
            new("Hüseyin", "Kılıç", "0532 555 31 01", "İstanbul", "34A1",
                [new("DrivingLicense", 2140, Pdf: true), new("Src", 620), new("Psychotechnical", 410), new("TachographCard", 900)],
                Vehicle: Plates.Tractor1, Notes: "Frigorifik taşıma deneyimli; 14 yıllık sürücü."),
            new("Ramazan", "Doğan", "0533 555 31 02", "Kocaeli", "41B2",
                [new("DrivingLicense", 1280), new("Src", 1100), new("Psychotechnical", 16, "Yenileme randevusu alındı."), new("AdrCertificate", 540, Pdf: true), new("TachographCard", 320)],
                Vehicle: Plates.Tractor2, Notes: "ADR sertifikalı (tanker hariç); tehlikeli madde seferlerinde öncelikli."),
            new("İsmail", "Yavuz", "0535 555 31 03", "İstanbul", "34C3",
                [new("DrivingLicense", 760), new("Src", 28, "Süresi doluyor; yenileme kursuna yazıldı."), new("Psychotechnical", 880), new("TachographCard", 1500)],
                Vehicle: Plates.Tractor3),
            new("Mustafa", "Çetin", "0536 555 31 04", "İstanbul", "34D4",
                [new("DrivingLicense", 3010), new("Src", 1420), new("Psychotechnical", 1260), new("TachographCard", 700)],
                Vehicle: Plates.Tractor5, Notes: "Uluslararası sefer deneyimi (Almanya, Hollanda); Schengen vizesi geçerli."),
            new("Orhan", "Aktaş", "0537 555 31 05", "İstanbul", "34E5",
                [new("DrivingLicense", 1890), new("Src", 230), new("Psychotechnical", -12, "Süresi doldu; yenilenene kadar uzun yola verilmeyecek.")],
                Vehicle: Plates.Truck1),
            new("Sedat", "Korkmaz", "0538 555 31 06", "Kocaeli", "41F6",
                [new("DrivingLicense", 2450), new("Src", 980), new("Psychotechnical", 730)],
                Vehicle: Plates.Truck2),
            new("Kadir", "Şimşek", "0539 555 31 07", "İstanbul", "34G7",
                [new("DrivingLicense", 55, "Ehliyet yenileme süresi yaklaşıyor."), new("Src", 1310), new("Psychotechnical", 1310)],
                Vehicle: Plates.LightTruck1, Notes: "Şehir içi dağıtım."),
            new("Volkan", "Erdoğan", "0541 555 31 08", "İstanbul", "34H8",
                [new("DrivingLicense", 2800), new("Src", 1700), new("Psychotechnical", 1700)],
                Vehicle: Plates.Van1, Status: "onLeave", Notes: "Yıllık izinde; ay sonunda dönüyor."),
            new("Nuri", "Bozkurt", "0542 555 31 09", "İstanbul", "34J9",
                [new("DrivingLicense", 400), new("Src", -210, "Emeklilik nedeniyle yenilenmedi."), new("Psychotechnical", -380)],
                Status: "passive", Notes: "Emekli oldu; kart geçmiş seferler için korunuyor."),
            new("Bekir", "Uçar", "0543 555 31 10", "Adana", "01K1",
                [new("DrivingLicense", 1650), new("Src", 840), new("Psychotechnical", 505), new("AdrCertificate", 75)],
                Subcontracted: true, Vehicle: "01YLD345", Notes: "Yıldız Nakliyat sürücüsü; Adana - Mersin - Marmara hattı."),
            new("Cengiz", "Polater", "0544 555 31 11", "Adana", "01L2",
                [new("DrivingLicense", 990), new("Src", 45, "Taşıyıcıdan güncel belge istendi."), new("Psychotechnical", 300, Revoked: true, Notes: "Hatalı yüklenen belge; iptal edildi.")],
                Subcontracted: true, Notes: "Yıldız Nakliyat sürücüsü."),
        ],
        CarrierTerms:
        [
            new("2025 yurt içi komple taşıma", "YN-2025-014", 700, -336, "TRY", 45, "Adana/Mersin - Marmara hattı komple: 52.000 TL + KDV; bekleme 6 saatten sonra 1.500 TL/saat.", "2025: 38 sefer, 2 gecikme, hasar yok."),
            new("2026 yurt içi komple ve parsiyel", "YN-2026-003", 335, 30, "TRY", 30, "Komple: Adana/Mersin - Marmara 64.000 TL + KDV; Marmara - İç Anadolu 41.000 TL + KDV. Parsiyel: 2,40 TL/kg, en az 2 ton. Akaryakıt farkı üç ayda bir güncellenir.", "Zamanında teslim %96; bir sevkiyatta ambalaj hasarı (tutanaklı). İletişim iyi, evrak dönüşü 7 gün."),
            new("2027 yurt içi (taslak, görüşülüyor)", "YN-2027-001", -31, 395, "TRY", 30, "Teklif: komple hat fiyatlarına %22 artış; vade 30 gün. Karşı teklif bekleniyor.", null, Active: false),
        ],
        Requests:
        [
            new("S01", DemoMasterData.AnkaGida, "Ftl", "anka", "ankara-market", -21, 1, "Paketli süt ürünleri ve şarküteri (+4 °C soğuk zincir), 30 palet", 18_000m, 70m, 30, 12.0m, "can", Freight: 46_500m, Notes: "Isı kayıt cihazı çıktısı teslimde alıcıya verilecek."),
            new("S02", DemoMasterData.MarmaraOtomotiv, "Ftl", "marmara", "gebze-antrepo", -14, 0, "Otomotiv yedek parça (fren diski, amortisör), 24 palet", 14_000m, 55m, 24, 9.6m, "can", Freight: 19_800m),
            new("S03", DemoMasterData.EgeTekstil, "Ltl", "ege", "istanbul-konfeksiyon", -10, 1, "Top kumaş, 12 palet", 6_000m, 28m, 12, 4.8m, "elif", Freight: 14_200m),
            new("S04", DemoMasterData.EgeTekstil, "Ltl", "ege", "bursa-konfeksiyon", -10, 1, "Pamuk ipliği kolileri, 8 palet", 4_000m, 18m, 8, 3.2m, "elif", Freight: 9_600m),
            new("S05", DemoMasterData.BosforKimya, "Ftl", "bosfor", "mersin-liman", -7, 1, "İzopropil alkol, 160 kg varil (ADR sınıf 3, UN 1219), 26 palet", 20_000m, 60m, 26, 10.4m, "can", Freight: 78_000m, Hazardous: true, Notes: "ADR'li araç ve sürücü; liman giriş randevusu 08:00."),
            new("S06", DemoMasterData.AnadoluElektronik, "Ltl", "anadolu", "izmir-bayi", -5, 1, "Küçük ev aletleri ve aksesuar kolileri, 10 palet", 3_000m, 20m, 10, 4.0m, "can", Freight: 12_400m),
            new("S07", DemoMasterData.AnkaGida, "Ftl", "anka", "antalya-otel", -1, 1, "Dondurulmuş gıda (-18 °C), 28 palet", 16_000m, 65m, 28, 11.2m, "can", Freight: 58_000m, Notes: "Teslim randevulu: 07:00 - 10:00."),
            new("S08", DemoMasterData.MarmaraOtomotiv, "Ftl", "marmara", "stuttgart", -2, 6, "Motor kablo demeti ve döküm parçalar, 22 palet (CMR, T1)", 12_000m, 52m, 22, 8.8m, "can", Freight: 4_350m, FreightCurrency: "EUR", Notes: "Kapıkule çıkışlı; ihracat beyannamesi Şahin Gümrük'te."),
            new("S09", DemoMasterData.BosforKimya, "Ltl", "bosfor", "konya-plastik", 0, 1, "HDPE granül, 25 kg torba, 8 palet", 5_000m, 18m, 8, 3.2m, "elif", Freight: 15_500m),
            new("S10", DemoMasterData.BosforKimya, "Ltl", "bosfor", "eskisehir-plastik", 0, 1, "Polipropilen granül, 6 palet", 3_000m, 14m, 6, 2.4m, "elif", Freight: 9_200m),
            new("S11", DemoMasterData.AnkaGida, "Ftl", "tuzla-depo", "bursa-market", 1, 0, "Zeytinyağı ve kuru gıda kolileri, 18 palet", 10_000m, 40m, 18, 7.2m, "can", Freight: 16_800m),
            new("S12", DemoMasterData.ToroslarTarim, "Ftl", "toroslar", "istanbul-hal", 2, 2, "Narenciye (portakal, mandalina) kasalı, 33 palet", 22_000m, 80m, 33, 13.2m, "can", Freight: 72_000m, Notes: "Sezonluk; hal girişi gece 02:00'den önce."),
            new("S13", DemoMasterData.DeltaYapi, "Ltl", "delta", "kayseri-santiye", 4, 1, "Alüminyum doğrama profili ve aksesuar, 10 palet", 7_000m, 26m, 10, 6.0m, "can", Freight: 18_900m, Notes: "Şantiyede forklift yok; liftli araç ya da elle indirme."),
            new("S14", DemoMasterData.AnadoluElektronik, "Ltl", "anadolu", "ankara-magaza", 4, 1, "Televizyon ve beyaz eşya aksesuarı, 6 palet", 2_500m, 14m, 6, 2.4m, "elif", Freight: 8_700m),
            new("S15", DemoMasterData.EgeTekstil, "Ftl", "ege", "sofya", 7, 3, "Hazır giyim kolileri (askılı ve kolili), 26 palet", 15_000m, 70m, 26, 10.4m, "can", Freight: 2_150m, FreightCurrency: "EUR", Notes: "Hamzabeyli çıkışlı planlanacak."),
            new("S16", DemoMasterData.MarmaraOtomotiv, "Express", "marmara", "anadolu", 1, 0, "Acil yedek parça (hat duruşu), 3 palet", 1_200m, 5m, 3, 1.2m, "elif", Freight: 9_500m, Notes: "Aynı gün teslim; panelvan yeterli."),
            new("S17", DemoMasterData.BosforKimya, "Ftl", "bosfor", "adana-fabrika", 3, 1, "Titanyum dioksit pigment, 25 kg torba, 24 palet", 24_000m, 48m, 24, 9.6m, "can", Freight: 66_000m, CancelShipment: "Müşteri siparişi iptal etti; alıcı fabrika üretimi durdurdu."),
            new("S18", DemoMasterData.AnkaGida, "Ftl", "anka", "trabzon-market", 6, 2, "Kuru gıda ve içecek kolileri, 30 palet", 19_000m, 72m, 30, 12.0m, "can", Freight: 84_000m),
            new("R19", DemoMasterData.ToroslarTarim, "Ftl", "toroslar", "ankara-market", 9, 1, "Limon ve greyfurt kasalı, 30 palet", 20_000m, 75m, 30, 12.0m, "can", Outcome: "new"),
            new("R20", DemoMasterData.AnadoluElektronik, "Groupage", "anadolu", "izmir-bayi", 5, 2, "E-ticaret siparişleri (karma koli), 4 palet", 900m, 8m, 4, 1.6m, "elif", Outcome: "new", ExternalRef: "AE-SIP-2026-48817", Notes: "Müşteri sipariş sisteminden otomatik açıldı."),
            new("R21", DemoMasterData.DeltaYapi, "Ftl", "delta", "adana-fabrika", 2, 1, "Hazır beton katkı kimyasalı, IBC tank (ADR sınıf 8), 18 adet", 21_000m, 22m, 18, 9.0m, "can", Outcome: "reject", Reason: "İstenen tarihte ADR sınıf 8 için uygun araç ve sürücü yok; en erken bir hafta sonrası önerildi.", Hazardous: true),
            new("R22", DemoMasterData.EgeTekstil, "Ltl", "ege", "ankara-magaza", 3, 1, "Mağaza sevkiyatı, hazır giyim kolileri, 5 palet", 1_800m, 12m, 5, 2.0m, "elif", Outcome: "cancel", Reason: "Müşteri sevkiyatı kendi aracıyla yapacağını bildirdi."),
            new("R23", DemoMasterData.MarmaraOtomotiv, "Ftl", "marmara", "gebze-antrepo", 8, 0, "Otomotiv yedek parça, 26 palet (antrepo girişi)", 15_500m, 60m, 26, 10.4m, "can", Outcome: "new"),
        ],
        Trips:
        [
            new("T01", -21, 1, "completed", "Kılıç", [new("S01", "delivered")], Plates.Tractor1, Plates.TrailerFrigo, Notes: "Frigo +4 °C; dönüşte Ankara'dan boş."),
            new("T02", -14, 0, "completed", "Doğan", [new("S02", "delivered")], Plates.Tractor2, Plates.Trailer1),
            new("T03", -10, 1, "completed", "Yavuz", [new("S03", "delivered"), new("S04", "partial")], Plates.Tractor3, Plates.Trailer2, Notes: "Parsiyel: önce İstanbul, sonra Bursa teslimi."),
            new("T04", -7, 1, "completed", "Uçar", [new("S05", "delivered")], "01YLD345", "01YLD346", Subcontracted: true, Settlement: 64_000m, Notes: "Taşeron: Yıldız Nakliyat (ADR'li araç)."),
            new("T05", -5, 1, "completed", "Aktaş", [new("S06", "failed")], Plates.Truck1),
            new("T06", -1, 1, "inProgress", "Kılıç", [new("S07", "inTransit")], Plates.Tractor1, Plates.TrailerFrigo, Notes: "Frigo -18 °C; teslim randevulu."),
            new("T07", -2, 6, "inProgress", "Çetin", [new("S08", "inTransit")], Plates.Tractor5, Plates.Trailer1, CoDriver: "Yavuz", Notes: "Çift sürücü; Kapıkule - Sofya - Belgrad - Viyana güzergâhı.",
                Extra:
                [
                    new("border", "Edirne", "Kapıkule Sınır Kapısı", 15, "İhracat çıkış işlemleri; T1 açılışı."),
                    new("rest", "Belgrad", "Otoyol dinlenme tesisi, E75", 17, "Zorunlu günlük dinlenme."),
                ]),
            new("T08", 0, 1, "inProgress", "Aktaş", [new("S09", "inTransit"), new("S10", "loading")], Plates.Truck1, Notes: "Parsiyel dağıtım: Konya ve Eskişehir."),
            new("T09", 1, 0, "ready", "Doğan", [new("S11")], Plates.Tractor2, Plates.Trailer4),
            new("T10", 2, 2, "ready", "Polater", [new("S12")], Subcontracted: true, Settlement: 64_000m, Notes: "Taşeron: Yıldız Nakliyat; araç plakası yükleme günü bildirilecek."),
            new("T11", 4, 1, "planning", "Korkmaz", [new("S13"), new("S14")], Plates.Truck2, Notes: "Kapasite kontrolü yapılacak; gerekirse 34 ACK 301 ile değiştirilecek.",
                Extra: [new("emptyReturn", "Kocaeli", "Acme Lojistik Gebze Gümrüklü Antrepo")]),
            new("T12", 3, 1, "cancelled", "Yavuz", [new("S17")], Plates.Tractor3, Plates.Trailer2, CancelReason: "Müşteri yüklemeyi iptal etti; araç başka sefere kaydırıldı."),
            new("T13", 6, 2, "planning", null, [new("S18")], Notes: "Araç ve sürücü ataması bekliyor (Karadeniz hattı)."),
        ],
        Deliveries:
        [
            new("S01", "Gökhan Arı (depo vardiya amiri)", Notes: "Isı kaydı uygun; 30 palet sayılarak teslim edildi."),
            new("S02", "Burak Çelik (antrepo sorumlusu)"),
            new("S03", "Meryem Tan (kumaş depo şefi)"),
            new("S04", "Halil Şen (ambar memuru)", Shortage: true, Notes: "8 paletten 7'si teslim edildi; 1 palet (24 koli) yüklemede eksik çıkmış, tutanak tutuldu."),
            new("S05", "Liman saha operatörü Yunus Eren", Notes: "Konteyner dolum sahasına teslim; tehlikeli madde giriş formu imzalandı."),
            new("S06", string.Empty, FailureReason: "Alıcı depo kapalıydı (envanter sayımı); teslim randevusu yeniden alınacak.", Notes: "Araç İzmir aktarma noktasına bırakıldı."),
        ],
        Expenses:
        [
            new("T01", "Fuel", "İstanbul - Ankara gidiş dönüş motorin", 0, 19_320m, DocumentNo: "PY-2026-118204", Liters: 420m, OdometerKm: 470_480),
            new("T01", "Toll", "Kuzey Marmara ve Anadolu Otoyolu geçişleri", 0, 1_640m, DocumentNo: "HGS-11-2026-0412"),
            new("T01", "Allowance", "Sürücü harcırahı (1 gece konaklamalı)", 1, 1_500m),
            new("T02", "Toll", "Osmangazi Köprüsü geçişi (gidiş)", 0, 2_135m, DocumentNo: "HGS-11-2026-0588"),
            new("T02", "Fuel", "Bursa çıkışı motorin", 0, 8_740m, DocumentNo: "PY-2026-119877", Liters: 190m, OdometerKm: 301_900),
            new("T03", "Fuel", "İzmir - İstanbul motorin", 0, 16_560m, DocumentNo: "PY-2026-121330", Liters: 360m, OdometerKm: 571_950),
            new("T03", "Fine", "Hız ihlali cezası (Bursa çevre yolu, radar)", 1, 2_168m, DocumentNo: "TC-16-2026-774120", ChargeToDriver: true),
            new("T03", "Parking", "Merter TIR parkı gece bekleme", 0, 600m, "reject", "Fiş eklenmedi; fişle yeniden gönderin."),
            new("T05", "Fuel", "İstanbul - İzmir motorin", 0, 9_660m, DocumentNo: "PY-2026-123015", Liters: 210m, OdometerKm: 229_400),
            new("T05", "Allowance", "Sürücü harcırahı (teslim edilemeyen yük nedeniyle ek gün)", 1, 1_500m, "pending"),
            new("T05", "Other", "İzmir aktarma deposu günlük ardiye", 1, 2_400m, "pending", DocumentNo: "ARD-2026-0091"),
            new("T06", "Fuel", "Tuzla çıkışı motorin (frigo ünitesi dahil)", 0, 21_160m, "pending", DocumentNo: "PY-2026-124466", Liters: 460m, OdometerKm: 472_950),
            new("T07", "Fuel", "Bursa çıkışı motorin (depo dolumu)", 0, 39_100m, DocumentNo: "PY-2026-124102", Liters: 850m, OdometerKm: 119_250),
            new("T07", "Toll", "Bulgaristan ve Sırbistan otoyol geçiş ücretleri", 1, 186m, "pending", DocumentNo: "BG-VIN-5520187", Currency: "EUR"),
            new("T07", "Allowance", "Yurt dışı sefer harcırahı (2 sürücü, 6 gün avans)", 0, 960m, Currency: "EUR"),
            new("T08", "Toll", "Osmangazi Köprüsü ve İstanbul - İzmir Otoyolu", 0, 2_480m, "pending", DocumentNo: "HGS-12-2026-0033"),
            new("T12", "Allowance", "Sefer avansı (sefer iptal edildi; iade edilecek)", 0, 1_000m, "pending"),
        ]);

    private static readonly Scenario Beta = new(
        PlannerKey: "hakan", ApproverKey: "mehmet", Carrier: DemoMasterData.DoguNakliyat, FuelSupplier: null,
        Places:
        [
            new("Karadeniz Fındık Giresun Tesisi", "Factory", "TR", "Giresun", "Merkez", "Teyyaredüzü Mah. Fındık Cad. No: 6", "28200", 40.9128m, 38.3895m),
            new("İç Anadolu Çelik Konya Fabrikası", "Factory", "TR", "Konya", "Selçuklu", "Konya OSB Büyük Kayacık Mah. 101. Cad. No: 4", "42300", 37.9981m, 32.6214m),
            new("Trakya Cam Lüleburgaz Fabrikası", "Factory", "TR", "Kırklareli", "Lüleburgaz", "Lüleburgaz OSB 3. Sok. No: 11", "39750", 41.4039m, 27.3569m),
            new("Samsunport Limanı", "Port", "TR", "Samsun", "İlkadım", "Liman Cad. No: 1", "55100", 41.2975m, 36.3406m),
            new("Kapıkule Sınır Kapısı", "BorderGate", "TR", "Edirne", "Merkez", "Kapıkule Gümrük Sahası", "22100", 41.7178m, 26.3517m),
            new("Hamburg Limanı Windhukkai Terminali", "Port", "DE", "Hamburg", "HafenCity", "Am Windhukkai 5", "20457", 53.5244m, 10.0153m),
            new("Erzurum Aktarma Deposu", "Depot", "TR", "Erzurum", "Yakutiye", "Nakliyeciler Sitesi A Blok No: 7", "25100", 39.9334m, 41.2769m),
        ],
        Drivers:
        [
            new("Osman", "Tunç", "0532 555 41 01", "Samsun", "55A1",
                [new("DrivingLicense", 1720, Pdf: true), new("Src", 390), new("Psychotechnical", 24, "Yenileme randevusu alındı.")],
                Notes: "Karadeniz - İç Anadolu hattı."),
            new("Erkan", "Balcı", "0533 555 41 02", "Trabzon", "61B2",
                [new("DrivingLicense", 2600), new("Src", 1150), new("Psychotechnical", 1150), new("TachographCard", -8, "Kart süresi doldu; yenisi basımda.")]),
            new("Yasin", "Güler", "0535 555 41 03", "Samsun", "55C3",
                [new("DrivingLicense", 830), new("Src", 610), new("Psychotechnical", 460)],
                Status: "onLeave", Notes: "Raporlu; iki hafta sonra dönüyor."),
            new("Fikret", "Aydemir", "0536 555 41 04", "Erzurum", "25D4",
                [new("DrivingLicense", 1480), new("Src", 720, Pdf: true), new("Psychotechnical", 90)],
                Subcontracted: true, Notes: "Doğu Nakliyat sürücüsü; uluslararası sefer deneyimli."),
            new("Murat", "Yıldız", "0537 555 41 05", "Erzurum", "25E5",
                [new("DrivingLicense", 2050), new("Src", -35, "Süresi doldu; taşıyıcıdan güncel belge istendi."), new("Psychotechnical", 540)],
                Subcontracted: true, Notes: "Doğu Nakliyat sürücüsü.", UserKey: "murat"),
        ],
        CarrierTerms:
        [
            new("2025 çerçeve taşıma anlaşması", "DN-2025-007", 690, -326, "TRY", 45, "Komple: km başına 34 TL + KDV; en az 400 km.", "2025: 61 sefer, zamanında teslim %93."),
            new("2026 çerçeve taşıma anlaşması", "DN-2026-002", 325, 40, "TRY", 30, "Komple: km başına 46 TL + KDV; en az 400 km. Bekleme 8 saatten sonra 1.250 TL/saat. Uluslararası seferler ayrıca EUR üzerinden fiyatlanır.", "Zamanında teslim %95; bir cam sevkiyatında kırık (sigortadan karşılandı)."),
        ],
        Requests:
        [
            new("B01", DemoMasterData.KaradenizFindik, "Ftl", "karadeniz", "mersin-liman", -18, 2, "İç fındık (vakumlu, 25 kg koli), 24 palet; ihracat yükü", 20_000m, 58m, 24, 9.6m, "mehmet", Freight: 74_000m, Notes: "Konteyner dolumu limanda; gemi kesim saati 16:00."),
            new("B02", DemoMasterData.IcAnadoluCelik, "Ftl", "celik", "gaziantep-insaat", -9, 1, "Çelik kutu profil ve sac (demetli), açık yükleme", 24_000m, 30m, 0, 13.6m, "hakan", Freight: 58_500m),
            new("B03", DemoMasterData.TrakyaCam, "Ftl", "cam", "istanbul-cam", -4, 0, "Düz cam (A sehpalı), 20 sehpa", 18_000m, 42m, 20, 10.0m, "hakan", Freight: 27_500m, Notes: "Kırılacak yük; sehpalar çift spanzetle bağlanacak."),
            new("B04", DemoMasterData.AkdenizNarenciye, "Ftl", "narenciye", "ankara-hal", -1, 1, "Portakal ve limon (kasalı, frigorifik +6 °C), 32 palet", 19_000m, 78m, 32, 12.8m, "mehmet", Freight: 49_000m),
            new("B05", DemoMasterData.KaradenizFindik, "Ftl", "karadeniz", "hamburg", 2, 7, "Kavrulmuş iç fındık (big bag), 22 palet; CMR", 21_000m, 60m, 22, 8.8m, "mehmet", Freight: 5_400m, FreightCurrency: "EUR", Notes: "Kapıkule çıkışlı; ATR ve bitki sağlık sertifikası müşteride."),
            new("B06", DemoMasterData.IcAnadoluCelik, "Ftl", "celik", "erzurum-celik", 5, 2, "Nervürlü inşaat demiri (12 m boy), bağlı", 22_000m, 26m, 0, 13.6m, "hakan", Freight: 69_000m),
            new("B07", DemoMasterData.TrakyaCam, "Ftl", "cam", "izmir-cam", 8, 1, "Temperli cam (A sehpalı), 18 sehpa", 16_500m, 38m, 18, 9.0m, "hakan", Freight: 44_000m),
            new("B08", DemoMasterData.AkdenizNarenciye, "Ftl", "narenciye", "samsun-liman", 1, 2, "Mandalina (kasalı, frigorifik), 33 palet", 20_500m, 80m, 33, 13.2m, "mehmet", Outcome: "reject", Reason: "İstenen tarihte frigorifik araç bulunamadı; iki gün sonrası için yeniden talep açılabilir."),
            new("B09", DemoMasterData.KaradenizFindik, "Ltl", "karadeniz", "ankara-hal", 6, 1, "Fındık ezmesi (kovalı), 10 palet", 6_500m, 20m, 10, 4.0m, "mehmet", Outcome: "new"),
            new("B10", DemoMasterData.IcAnadoluCelik, "Ftl", "celik", "istanbul-cam", 3, 1, "Galvaniz rulo sac, 6 rulo", 23_500m, 18m, 0, 9.0m, "hakan", Freight: 52_000m, CancelShipment: "Müşteri sevkiyatı sonraki aya erteledi."),
        ],
        Trips:
        [
            new("BT1", -18, 2, "completed", "Aydemir", [new("B01", "delivered")], Subcontracted: true, Settlement: 58_000m, Notes: "Taşeron: Doğu Nakliyat (tenteli TIR)."),
            new("BT2", -9, 1, "completed", "Yıldız", [new("B02", "delivered")], Subcontracted: true, Settlement: 46_500m, Notes: "Taşeron: Doğu Nakliyat (açık kasa dorse)."),
            new("BT3", -4, 0, "completed", "Aydemir", [new("B03", "partial")], Subcontracted: true, Settlement: 21_000m),
            new("BT4", -1, 1, "inProgress", "Yıldız", [new("B04", "inTransit")], Subcontracted: true, Settlement: 39_000m, Notes: "Frigorifik dorse; +6 °C."),
            new("BT5", 2, 7, "ready", "Aydemir", [new("B05")], Subcontracted: true, Settlement: 4_200m, SettlementCurrency: "EUR",
                Extra: [new("border", "Edirne", "Kapıkule Sınır Kapısı", 15, "İhracat çıkış işlemleri.")]),
            new("BT6", 5, 2, "planning", "Tunç", [new("B06")], Notes: "Araç teyidi bekleniyor; taşıyıcıdan açık kasa dorse istenecek."),
            new("BT7", 3, 1, "cancelled", "Yıldız", [new("B10")], Subcontracted: true, Settlement: 30_000m, CancelReason: "Müşteri yüklemeyi erteledi; taşıyıcıya bildirildi."),
        ],
        Deliveries:
        [
            new("B01", "Liman antrepo memuru Tarık Uslu", Notes: "24 palet konteynere aktarıldı; mühür no TR4471120."),
            new("B02", "Şantiye şefi Levent Öz"),
            new("B03", "Ambar sorumlusu Nevzat Kurt", Damaged: true, Notes: "20 sehpadan 19'u teslim alındı; 1 sehpada kırık nedeniyle alıcı kabul etmedi, hasar tutanağı düzenlendi."),
        ],
        Expenses:
        [
            new("BT1", "Other", "Mersin Limanı giriş ve terminal hizmet bedeli", 2, 3_450m, DocumentNo: "MIP-2026-55018"),
            new("BT1", "Toll", "Otoyol ve tünel geçişleri (firma HGS hesabı)", 0, 1_980m, DocumentNo: "HGS-11-2026-2207"),
            new("BT2", "Fuel", "Konya çıkışı motorin (firma yakıt kartı)", 0, 18_400m, DocumentNo: "YK-2026-30417", Liters: 400m, OdometerKm: 612_300),
            new("BT2", "Other", "Kantar tartım ücreti", 0, 450m, DocumentNo: "KNT-42-88120"),
            new("BT3", "Parking", "İkitelli TIR parkı bekleme", 0, 500m, "reject", "Anlaşma gereği park ücreti taşıyıcıya aittir."),
            new("BT3", "Other", "Hasar tespit ekspertiz ücreti", 0, 2_400m, "pending", DocumentNo: "EKS-2026-0311"),
            new("BT4", "Allowance", "Yükleme refakatçisi harcırahı", 0, 900m, "pending"),
            new("BT7", "Other", "Yükleme randevusu iptal bedeli", 0, 750m, "pending"),
        ]);
}
