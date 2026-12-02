namespace Modulix.Api.Development.Demo;

/// <summary>Siparişin örnek veride bırakılacağı aşama; her aşama öncekilerin adımlarını da içerir.</summary>
public enum DemoOrderStage
{
    Draft,
    PendingApproval,
    ReturnedToDraft,
    CancelledDraft,
    Approved,
    HandoverPreparing,
    HandoverReady,
    HandoverSent,
    HandoverInfoRequested,
    Accepted,
    InOperation,
}

/// <summary>Teslimat: <see cref="Day"/> bugüne göre gün farkı. Outcome: Planned, Delivered, Failed, Rescheduled (başarısız + yeniden planlandı), Cancelled.</summary>
public sealed record DemoDelivery(int Day, string Outcome, (string Line, decimal Quantity)[] Lines, string? Receiver = null, string? Note = null, bool Evidence = false);

/// <summary>Hizmet başlangıcı. State: Planned, Started, Confirmed (başladı + müşteri onayı), Completed.</summary>
public sealed record DemoService(string Line, int Day, string State, string? ConfirmedBy = null);

/// <summary>Değişiklik talebi. State: Pending, Approved, Rejected, Withdrawn. Header: alan → yeni değer; LineQuantity: kalem miktarı azaltma.</summary>
public sealed record DemoChange(string State, string Reason, (string Field, string Value)[] Header, (string Line, decimal Quantity)? LineQuantity = null, string? DecisionNote = null);

/// <summary>
/// Örnek sipariş. <see cref="StartDay"/>/<see cref="DeliveryDay"/> bugüne göre gün farkıdır. <see cref="Team"/> verilirse devir
/// sorumlusu kişi değil ekiptir (işler "atama bekliyor" açılır). Final: Close, ForceClose, Cancel (gerekçe <see cref="FinalReason"/>).
/// </summary>
public sealed record DemoOrder(
    string Customer, string Title, string OwnerKey, string Currency, DemoOrderStage Stage, int StartDay, int DeliveryDay, string Location, string Address,
    string Scope, string Risks, DemoQuoteLine[] Lines)
{
    public string Priority { get; init; } = "Normal";

    public string? Team { get; init; }

    public string? StageNote { get; init; }

    public bool InfoRound { get; init; }

    public (string Line, decimal Quantity)[]? Partial { get; init; }

    public DemoChange[] Changes { get; init; } = [];

    public DemoDelivery[] Deliveries { get; init; } = [];

    public DemoService[] Services { get; init; } = [];

    /// <summary>Awaiting: işlere dokunma; Assigned: yalnızca ata; Auto: teslimat ve hizmet durumundan türet.</summary>
    public string Jobs { get; init; } = "Auto";

    public bool ServiceAfterDelivery { get; init; }

    public bool ManualServiceJob { get; init; }

    public string? Final { get; init; }

    public string? FinalReason { get; init; }
}

public sealed partial class OrdersDemoPart
{
    private const string P = "Product";
    private const string S = "Service";
    private const string PaymentTerms = "Fatura tarihinden itibaren 30 gün vadeli, banka havalesi";
    private const string DeliveryTerms = "Yükleme ve boşaltma müşteri sorumluluğundadır; bekleme 4 saatten sonra ücretlidir";

    private static readonly DemoQuoteLine Logger = new(P, "Tek kullanımlık sıcaklık kayıt cihazı", 14m, "Adet", 650m);

    /// <summary>Acme Lojistik'in siparişleri: taşıma, depolama ve ambalaj malzemesi; yaşam döngüsünün her aşamasından örnek.</summary>
    private static readonly DemoOrder[] Orders =
    [
        new(DemoMasterData.EgeTekstil, "İhracat konteyner taşıma ve antrepo hizmeti", "can", "EUR", DemoOrderStage.InOperation, -40, -5,
            "Çiğli / İzmir", "Atatürk OSB 10006 Sok. No: 22, Çiğli / İzmir",
            "Çiğli fabrikasından Alsancak Limanı'na 12 adet 40' HC konteyner taşıması, antrepoda geçici depolama ve gümrük koordinasyonu.",
            "Gemi kesim saatine (cut-off) yetişmeyen konteyner bir sonraki sefere kalır.",
            [
                new(S, "Konteyner taşıma: Çiğli–Alsancak Limanı (40' HC)", 12m, "Sefer", 310m),
                new(S, "Antrepo depolama (palet/ay)", 120m, "Palet", 9.5m, "Monthly"),
                new(S, "Gümrük işlemleri koordinasyonu", 12m, "Dosya", 85m),
            ])
        {
            InfoRound = true,
            Services =
            [
                new("Konteyner taşıma: Çiğli–Alsancak Limanı (40' HC)", -38, "Completed", "Emre Güneş"),
                new("Antrepo depolama (palet/ay)", -38, "Completed", "Derya Koç"),
                new("Gümrük işlemleri koordinasyonu", -36, "Completed", "Derya Koç"),
            ],
            Final = "Close",
        },
        new(DemoMasterData.EgeTekstil, "Yurt içi parsiyel dağıtım ve ambalaj malzemesi", "can", "TRY", DemoOrderStage.InOperation, -20, -3,
            "Çiğli / İzmir", "Atatürk OSB 10006 Sok. No: 22, Çiğli / İzmir",
            "Ege bölgesindeki bayilere 45 parsiyel sevkiyat; palet ve streç film tedariki.",
            "Bayi teslim saatleri dar; randevusuz teslimat kabul edilmiyor.",
            [
                new(S, "Parsiyel dağıtım: Ege bölgesi", 45m, "Sefer", 2350m),
                new(P, "Ahşap palet 80x120 (ISPM-15)", 60m, "Adet", 420m),
                new(P, "Streç film 17 mikron (6'lı koli)", 15m, "Koli", 1150m),
            ])
        {
            Deliveries =
            [
                new(-10, "Delivered", [("Ahşap palet 80x120 (ISPM-15)", 60m), ("Streç film 17 mikron (6'lı koli)", 15m)], "Emre Güneş", "Depo girişinde sayılarak teslim alındı.", true),
            ],
            Services = [new("Parsiyel dağıtım: Ege bölgesi", -18, "Completed", "Emre Güneş")],
        },
        new(DemoMasterData.AnkaGida, "Aralık ayı frigorifik dağıtım seferleri", "ayse", "TRY", DemoOrderStage.InOperation, -7, 21,
            "Tuzla / İstanbul", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla / İstanbul",
            "Tuzla soğuk deposundan İzmir ve Ankara bölge depolarına +2/+8°C frigorifik komple araç seferleri; her sefer için sıcaklık kayıt cihazı.",
            "Soğuk zincir kırılması halinde ürün iadesi ve hasar bedeli riski.",
            [
                new(S, "Frigorifik komple araç taşıma: Tuzla–İzmir", 8m, "Sefer", 42000m),
                new(S, "Frigorifik komple araç taşıma: Tuzla–Ankara", 6m, "Sefer", 38500m),
                Logger,
            ])
        {
            Priority = "High",
            Deliveries =
            [
                new(-6, "Delivered", [(Logger.Name, 8m)], "Okan Tuncer", "İlk parti; cihazlar kalibrasyon sertifikalarıyla teslim edildi.", true),
                new(5, "Planned", [(Logger.Name, 6m)], Note: "İkinci parti Ankara seferleri öncesinde teslim edilecek."),
            ],
            Services =
            [
                new("Frigorifik komple araç taşıma: Tuzla–İzmir", -5, "Confirmed", "Selin Aydın"),
                new("Frigorifik komple araç taşıma: Tuzla–Ankara", 3, "Planned"),
            ],
        },
        new(DemoMasterData.BosforKimya, "ADR'li taşıma, antrepo ve güvenlik ekipmanı", "can", "TRY", DemoOrderStage.InOperation, -12, 14,
            "Dilovası / Kocaeli", "GEBKİM OSB Kimya Cad. No: 31, Dilovası / Kocaeli",
            "Sınıf 3 yanıcı sıvıların Dilovası–Mersin ADR'li taşıması, antrepoda ADR depolama ve güvenlik ekipmanı tedariki.",
            "ADR belgeli sürücü ve araç zorunlu; SRC-5 süresi dolan sürücü görevlendirilemez.",
            [
                new(S, "ADR'li komple araç taşıma: Dilovası–Mersin", 5m, "Sefer", 68000m),
                new(S, "Antrepo depolama: ADR sınıf 3 (palet/ay)", 60m, "Palet", 1450m, "Monthly"),
                new(P, "ADR uyarı levhası ve etiket seti", 10m, "Adet", 1250m),
                new(P, "Dökülme müdahale kiti (240 L)", 4m, "Adet", 7900m),
            ])
        {
            Priority = "High",
            InfoRound = true,
            Changes =
            [
                new("Approved", "Müşteri Mersin boşaltma noktasını liman içi terminal olarak değiştirdi.",
                    [("operationsNotes", "Mersin boşaltması liman içi terminalde yapılacak; giriş için 24 saat önce araç bildirimi şart.")],
                    DecisionNote: "Operasyon planı uygun, onaylandı."),
                new("Rejected", "Müşteri dökülme kiti adedini 3'e düşürmek istedi.", [], ("Dökülme müdahale kiti (240 L)", 3m),
                    "Kitler tedarikçiden sipariş edildi; adet azaltılamaz."),
            ],
            Deliveries =
            [
                new(-8, "Delivered", [("ADR uyarı levhası ve etiket seti", 10m), ("Dökülme müdahale kiti (240 L)", 2m)], "Murat Şen", "Levhalar araçlara takıldı.", true),
                new(-3, "Rescheduled", [("Dökülme müdahale kiti (240 L)", 2m)], Note: "Alıcı deposu sayım nedeniyle kapalıydı, teslim alınamadı."),
            ],
            Services =
            [
                new("ADR'li komple araç taşıma: Dilovası–Mersin", -9, "Started"),
                new("Antrepo depolama: ADR sınıf 3 (palet/ay)", -10, "Confirmed", "Murat Şen"),
            ],
        },
        new(DemoMasterData.MarmaraOtomotiv, "JIT milk-run toplama turları ve taşıma kasası", "ayse", "TRY", DemoOrderStage.InOperation, 7, 35,
            "Nilüfer / Bursa", "Nilüfer OSB Mavi Cad. No: 5, Nilüfer / Bursa",
            "Yan sanayi tedarikçilerinden günlük milk-run toplama ve Gebze montaj hattına JIT teslimat; katlanır kasa tedariki.",
            "Hat duruşu cezası: 30 dakikayı aşan gecikmede dakika başı ceza uygulanır.",
            [
                new(S, "Milk-run toplama turu: Nilüfer OSB–Gebze", 22m, "Sefer", 14800m),
                new(S, "Acil ekspres sevkiyat (panelvan)", 4m, "Sefer", 9500m),
                new(P, "Katlanır plastik kasa (600x400)", 200m, "Adet", 385m),
            ])
        {
            Priority = "Urgent",
            Jobs = "Assigned",
            ServiceAfterDelivery = true,
            Deliveries =
            [
                new(4, "Planned", [("Katlanır plastik kasa (600x400)", 120m)], Note: "İlk parti; turlar başlamadan tedarikçilere dağıtılacak."),
                new(11, "Planned", [("Katlanır plastik kasa (600x400)", 80m)]),
            ],
            Services =
            [
                new("Milk-run toplama turu: Nilüfer OSB–Gebze", 7, "Planned"),
                new("Acil ekspres sevkiyat (panelvan)", 7, "Planned"),
            ],
        },
        new(DemoMasterData.BosforKimya, "Varil paleti tedariki ve Bursa sevkiyatı", "can", "TRY", DemoOrderStage.InOperation, -25, -8,
            "Dilovası / Kocaeli", "GEBKİM OSB Kimya Cad. No: 31, Dilovası / Kocaeli",
            "Çelik varil paleti tedariki ve Dilovası–Bursa komple araç taşıması.",
            "Müşteri stok fazlası nedeniyle kalan paletleri iptal edebilir.",
            [
                new(S, "Komple araç taşıma: Dilovası–Bursa", 3m, "Sefer", 24000m),
                new(P, "Çelik varil paleti (4 varil)", 30m, "Adet", 1850m),
            ])
        {
            Deliveries = [new(-12, "Delivered", [("Çelik varil paleti (4 varil)", 18m)], "Murat Şen", "18 palet teslim edildi; kalan 12 palet müşteri talebiyle bekletiliyor.", true)],
            Services = [new("Komple araç taşıma: Dilovası–Bursa", -14, "Completed", "Murat Şen")],
            Final = "ForceClose",
            FinalReason = "Müşteri kalan 12 paleti iptal etti; teslim edilen miktar üzerinden mutabakat sağlandı.",
        },
        new(DemoMasterData.AnkaGida, "Antrepo çıkışlı mağaza dağıtımı", "ayse", "TRY", DemoOrderStage.InOperation, -4, 10,
            "Tuzla / İstanbul", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla / İstanbul",
            "Antrepodan millileşen ürünlerin Marmara bölgesi mağazalarına dağıtımı ve teşhir standı tedariki.",
            "Kampanya takvimi müşteri pazarlamasına bağlı; iptal riski var.",
            [
                new(S, "Parsiyel dağıtım: Marmara bölgesi", 30m, "Sefer", 2600m),
                new(P, "Karton teşhir standı", 25m, "Adet", 980m),
            ])
        {
            ManualServiceJob = true,
            Jobs = "Assigned",
            Deliveries = [new(2, "Cancelled", [("Karton teşhir standı", 25m)], Note: "Müşteri kampanyayı erteledi.")],
            Final = "Cancel",
            FinalReason = "Müşteri kampanyayı iptal etti; sevkiyat başlamadan sipariş iptal edildi.",
        },
        new(DemoMasterData.AnkaGida, "Soğuk hava deposu kiralama (ilk çeyrek)", "ayse", "TRY", DemoOrderStage.Accepted, 10, 100,
            "Tuzla / İstanbul", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla / İstanbul",
            "+4°C soğuk hava deposunda 80 palet yeri kiralama ve giriş/çıkış elleçleme.",
            "Depo doluluk oranı %92; ek palet talebi karşılanamayabilir.",
            [
                new(S, "Soğuk hava deposu palet yeri (+4°C, palet/ay)", 80m, "Palet", 1150m, "Monthly"),
                new(S, "Elleçleme (giriş/çıkış)", 320m, "Palet", 165m),
            ])
        {
            Team = "Antrepo vardiya ekibi",
            Jobs = "Awaiting",
        },
        new(DemoMasterData.MarmaraOtomotiv, "Yedek parça depolama ve sevk hazırlığı", "ayse", "TRY", DemoOrderStage.HandoverSent, 5, 95,
            "Gebze / Kocaeli", "Acme Lojistik Gebze Antreposu, Gebze / Kocaeli",
            "Yedek parçaların raflı depolanması, sipariş toplama ve bayi sevkiyatına hazırlık.",
            "Parça barkodları müşteri ERP'siyle eşleşmezse toplama hatası oluşur.",
            [
                new(S, "Raflı depolama (palet/ay)", 150m, "Palet", 890m, "Monthly"),
                new(S, "Sipariş toplama ve sevk hazırlığı", 600m, "Adet", 42m),
            ])
        {
            Changes =
            [
                new("Withdrawn", "Müşteri başlangıcı iki hafta ertelemeyi görüşüyor.", [("operationsNotes", "Başlangıç tarihi müşteri teyidine bağlı.")]),
            ],
        },
        new(DemoMasterData.BosforKimya, "Numune sevkiyatları ve UN onaylı ambalaj", "can", "TRY", DemoOrderStage.HandoverInfoRequested, 3, 30,
            "Gebze / Kocaeli", "GEBKİM OSB Kimya Cad. No: 31, Dilovası / Kocaeli",
            "Numune kimyasalların ADR'li parsiyel taşıması ve UN onaylı bidon tedariki.",
            "Numunelerin ADR sınıfı sevkiyattan önce netleşmeli.",
            [
                new(S, "ADR'li parsiyel taşıma: Gebze–İzmir", 6m, "Sefer", 12400m),
                new(P, "UN onaylı ambalaj (25 L bidon)", 40m, "Adet", 310m),
            ])
        {
            StageNote = "Numunelerin güvenlik bilgi formları (SDS) ve UN numaraları eksik; ADR sınıfı bilinmeden araç planlanamıyor.",
        },
        new(DemoMasterData.AnkaGida, "Bayram dönemi ek frigorifik seferler", "ayse", "TRY", DemoOrderStage.HandoverReady, 12, 20,
            "Tuzla / İstanbul", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla / İstanbul",
            "Bayram öncesi Antalya bölge deposuna 4 ek frigorifik sefer.",
            "Bayram trafiği nedeniyle transit süre uzayabilir.",
            [new(S, "Frigorifik komple araç taşıma: Tuzla–Antalya", 4m, "Sefer", 54000m)]),
        new(DemoMasterData.EgeTekstil, "Fuar malzemesi taşıma (Frankfurt)", "can", "EUR", DemoOrderStage.HandoverPreparing, 25, 40,
            "Çiğli / İzmir", "Messe Frankfurt, Ludwig-Erhard-Anlage 1, Frankfurt",
            "Fuar standı ve numunelerin İzmir–Frankfurt karayolu taşıması, fuar alanında elleçleme.",
            "ATA karnesi gecikirse çıkış yapılamaz.",
            [
                new(S, "Uluslararası karayolu taşıma: İzmir–Frankfurt", 2m, "Sefer", 3450m, TaxRate: 0m),
                new(S, "Fuar standı elleçleme ve geçici depolama", 1m, "Adet", 780m, TaxRate: 0m),
            ]),
        new(DemoMasterData.MarmaraOtomotiv, "Pres kalıbı taşıma (ağır yük)", "ayse", "TRY", DemoOrderStage.Approved, 15, 18,
            "Nilüfer / Bursa", "Nilüfer OSB Mavi Cad. No: 5, Nilüfer / Bursa",
            "İki adet pres kalıbının low-bed ile Bursa–Kocaeli taşıması ve yol izinleri.",
            "Özel yük taşıma izin belgesi gecikebilir.",
            [
                new(S, "Low-bed ağır yük taşıma: Bursa–Kocaeli", 2m, "Sefer", 86000m),
                new(S, "Yol refakat ve izin işlemleri", 2m, "Dosya", 12500m),
            ])
        {
            Changes =
            [
                new("Pending", "Müşteri kalıp revizyonu nedeniyle sevkiyatı bir hafta ertelemek istiyor.",
                    [("plannedStartDate", "+22"), ("plannedDeliveryDate", "+25"), ("commitments", "Kalıplar hafta sonu, fabrika duruşunda teslim edilecek.")]),
            ],
        },
        new(DemoMasterData.BosforKimya, "2027 yıllık ADR taşıma programı", "can", "TRY", DemoOrderStage.PendingApproval, 30, 395,
            "Dilovası / Kocaeli", "GEBKİM OSB Kimya Cad. No: 31, Dilovası / Kocaeli",
            "Yıl boyunca Dilovası–Aliağa hattında ayda iki ADR'li komple araç seferi.",
            "Akaryakıt fiyat farkı maddesi sözleşmede netleşmeli.",
            [new(S, "ADR'li komple araç taşıma: Dilovası–Aliağa", 24m, "Sefer", 46500m)]),
        new(DemoMasterData.AnkaGida, "Şubat kampanya sevkiyatları", "can", "TRY", DemoOrderStage.Draft, 60, 85,
            "Tuzla / İstanbul", "Aydınlı Mah. Sanayi Cad. No: 14, Tuzla / İstanbul",
            "Şubat kampanyası için Bursa bölge deposuna frigorifik seferler.",
            "Kampanya hacmi kesinleşmedi.",
            [
                new(S, "Frigorifik komple araç taşıma: Tuzla–Bursa", 10m, "Sefer", 21500m),
                Logger with { Quantity = 10m },
            ])
        {
            Partial = [("Frigorifik komple araç taşıma: Tuzla–Bursa", 6m), (Logger.Name, 10m)],
        },
        new(DemoMasterData.EgeTekstil, "Depo taşıma projesi (Çiğli–Kemalpaşa)", "can", "TRY", DemoOrderStage.ReturnedToDraft, 45, 60,
            "Çiğli / İzmir", "Kemalpaşa OSB 12. Sok. No: 4, Kemalpaşa / İzmir",
            "Mamul deposunun yeni tesise taşınması: 18 komple araç seferi ve forkliftli elleçleme.",
            "Yeni depo ruhsatı henüz alınmadı.",
            [
                new(S, "Komple araç taşıma: Çiğli–Kemalpaşa", 18m, "Sefer", 8900m),
                new(S, "Forkliftli elleçleme (gün)", 6m, "Adet", 14500m),
            ])
        {
            StageNote = "Teslim adresi ve tarihler müşteriyle yazılı teyit edilmeden onaylanamaz.",
        },
        new(DemoMasterData.MarmaraOtomotiv, "Deneme sevkiyatı (panelvan)", "ayse", "TRY", DemoOrderStage.CancelledDraft, 2, 3,
            "Nilüfer / Bursa", "Nilüfer OSB Mavi Cad. No: 5, Nilüfer / Bursa",
            "Yeni tedarikçiden tek seferlik deneme sevkiyatı.",
            "Yok.",
            [new(S, "Acil ekspres sevkiyat (panelvan)", 1m, "Sefer", 9500m)])
        {
            StageNote = "Müşteri deneme sevkiyatını kendi aracıyla yaptı.",
        },
    ];
}
