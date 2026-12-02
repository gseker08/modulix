namespace Modulix.Api.Development.Demo;

/// <summary>Depo örnek verisinin tabloları. Kodlar, numaralar ve miktarlar uydurmadır; GTİP kodları biçimce geçerlidir.</summary>
public sealed partial class WarehouseDemoPart
{
    private sealed record ZoneRow(string Code, string Name, bool Controlled, string Description);

    private sealed record LevelRow(string Key, string Name, string CharacterSet, int Min, int Max);

    /// <summary>Koridor: <see cref="Racks"/> raf, her rafta <see cref="Tiers"/> kat (0 ise raf en alt düğümdür: zemin bloğu, rampa).</summary>
    private sealed record AisleRow(string Value, string Name, string Zone, int Racks, int Tiers);

    private sealed record FacilityRow(
        string Code, string Name, string Description, bool Customs, bool Active, string? RootValue, LevelRow[] Levels, ZoneRow[] Zones, AisleRow[] Aisles);

    private sealed record PowerOfAttorneyRow(string Importer, int FromDaysAgo, int? ToInDays, string Scope, string Document, bool Active = true);

    private sealed record StockItemRow(string Code, string Name, string Unit, string Gtip, string? Description, bool Active = true);

    /// <summary><see cref="Sequence"/> tescil numarasının sıra bölümüdür ve satırlarla partiler beyannameye bununla başvurur.</summary>
    private sealed record DeclarationRow(
        int Sequence, int DaysAgo, string Importer, string Status, string Office, string ExternalReference, string Description,
        bool WithBroker = true, bool FreeCirculation = false);

    private sealed record DeclarationLineRow(
        int Declaration, int LineNo, string Item, string Description, string Container, int ContainerCount, decimal GrossKg, decimal NetKg,
        string Origin, decimal Quantity, string Unit);

    /// <summary><see cref="DeclarationLine"/>: "sıra/satır no" (antrepo partisi); serbest depo partisinde boş.</summary>
    private sealed record LotRow(string LotNo, string Item, string Owner, string? DeclarationLine, string Description);

    /// <summary>Hareket: <see cref="Document"/> benzersizdir; ters kayıt (<see cref="Reverses"/>) özgün hareketin belge numarasına başvurur.</summary>
    private sealed record MovementRow(
        string Type, string Lot, string? From, string? To, decimal Quantity, string Document, string User = "burak", string? Reason = null, string? Reverses = null);

    private static readonly string[] Owners =
        [DemoMasterData.BosforKimya, DemoMasterData.AnkaGida, DemoMasterData.EgeTekstil, DemoMasterData.MarmaraOtomotiv];

    /// <summary>Bütün stoğu sevk edilmiş, kapatılan parti.</summary>
    private const string ClosedLot = "TUZ-26-0006";

    private static readonly (string Code, string Name, string RegimeCode, string Letters)[] RegimeProfiles =
    [
        ("tr-7100-antrepo", "Türkiye — 7100 Antrepo rejimi", "7100", "AN"),
        ("tr-4000-serbest-dolasim", "Türkiye — 4000 Serbest dolaşıma giriş", "4000", "IM"),
    ];

    private static readonly FacilityRow[] Facilities =
    [
        new("TUZ", "Tuzla Serbest Depo", "Aydınlı Mah. Lojistik Cad. No: 8, Tuzla / İstanbul. 12.000 m² kapalı alan; raflı, zemin istif ve soğuk oda.",
            Customs: false, Active: true, RootValue: null,
            [
                new("koridor", "Koridor", "letters", 1, 2),
                new("raf", "Raf", "digits", 2, 2),
                new("kat", "Kat", "digits", 1, 1),
            ],
            [
                new("RAF", "Raflı alan", false, "Sırt sırta palet rafı; 3 kat, kat başına 1.000 kg."),
                new("SOGUK", "Soğuk oda", false, "+2 / +8 °C kontrollü oda; gıda ürünleri."),
                new("ZEMIN", "Zemin istif alanı", false, "Dökme ve ağır paletler için blok istif."),
                new("SEVK", "Sevkiyat rampası", false, "Çıkış hazırlık ve yükleme rampaları."),
            ],
            [
                new("A", "A koridoru", "RAF", 5, 3),
                new("B", "B koridoru", "RAF", 5, 3),
                new("S", "Soğuk oda", "SOGUK", 2, 2),
                new("Z", "Zemin blokları", "ZEMIN", 4, 0),
                new("R", "Rampalar", "SEVK", 2, 0),
            ]),
        new("GBZ", "Gebze Gümrüklü Antrepo (A Tipi)", "GEBKİM yolu üzeri, Dilovası / Kocaeli. A tipi genel antrepo; antrepo kodu A41000127. Gebze Gümrük Müdürlüğü'ne bağlı.",
            Customs: true, Active: true, RootValue: "GBZ",
            [
                new("tesis", "Tesis", "alphanumeric", 2, 4),
                new("koridor", "Koridor", "letters", 1, 1),
                new("raf", "Raf", "digits", 2, 2),
                new("kat", "Kat", "digits", 1, 1),
            ],
            [
                new("ANT", "Antrepo raflı alan", true, "Gümrük denetimindeki eşyanın depolandığı raflı alan."),
                new("ADR", "Tehlikeli madde bölümü", true, "Yanıcı ve tehlikeli kimyasallar; patlamaya karşı korumalı, taşma havuzlu."),
                new("KABUL", "Mal kabul ve muayene", true, "Araç boşaltma, sayım ve gümrük muayenesi alanı."),
            ],
            [
                new("A", "A koridoru", "ANT", 4, 3),
                new("B", "B koridoru", "ANT", 4, 3),
                new("C", "Tehlikeli madde koridoru", "ADR", 2, 3),
                new("K", "Kabul alanı", "KABUL", 2, 0),
            ]),
        new("IZM", "Aliağa Aktarma Deposu", "Kiralama sözleşmesi sona erdi; depo boşaltıldı ve kapatıldı.", Customs: false, Active: false, RootValue: null, [], [], []),
    ];

    private static readonly PowerOfAttorneyRow[] PowersOfAttorney =
    [
        new(DemoMasterData.BosforKimya, 400, 330, "Antrepo ve ithalat beyannameleri, antrepo giriş/çıkış işlemleri (doğrudan temsil).", "Gebze 4. Noterliği, yevmiye no 18457"),
        new(DemoMasterData.AnkaGida, 620, null, "Bütün gümrük işlemleri (süresiz genel vekâlet).", "Tuzla 2. Noterliği, yevmiye no 9021"),
        new(DemoMasterData.EgeTekstil, 345, 20, "İthalat ve dahilde işleme rejimi beyannameleri.", "Çiğli 1. Noterliği, yevmiye no 30112"),
        new(DemoMasterData.MarmaraOtomotiv, 395, -30, "Antrepo ve ithalat beyannameleri.", "Nilüfer 3. Noterliği, yevmiye no 12766"),
        new(DemoMasterData.MarmaraOtomotiv, 29, 336, "Antrepo ve ithalat beyannameleri (yenilenen vekâlet).", "Nilüfer 3. Noterliği, yevmiye no 27340"),
        new(DemoMasterData.BosforKimya, 1100, 730, "Yalnızca transit beyannameleri.", "Gebze 4. Noterliği, yevmiye no 4410 (azilname: yevmiye no 16203)", Active: false),
    ];

    private static readonly StockItemRow[] StockItems =
    [
        new("KMY-HDPE", "Yüksek yoğunluklu polietilen granül (HDPE)", "Kilogram", "390120900000", "25 kg torbalarda, paletli (1.250 kg/palet)."),
        new("KMY-PP", "Polipropilen granül (homopolimer)", "Kilogram", "390210000000", "25 kg torbalarda, paletli."),
        new("KMY-TIO2", "Titanyum dioksit pigment (rutil)", "Kilogram", "320611000000", "25 kg kraft torba; nemden korunmalı."),
        new("KMY-IPA", "İzopropil alkol, 160 kg varil", "Piece", "290512000000", "ADR sınıf 3 (yanıcı sıvı), UN 1219. Yalnızca tehlikeli madde bölümünde depolanır."),
        new("GDA-KAKAO", "Kakao tozu (şekersiz, alkalize)", "Kilogram", "180500000000", "25 kg çuval; kuru ve serin ortam."),
        new("GDA-KAHVE", "Çiğ kahve çekirdeği (Arabica)", "Kilogram", "090111000000", "60 kg jüt çuval."),
        new("GDA-ZYT", "Naturel sızma zeytinyağı 5 L teneke (4'lü koli)", "Box", "150920000000", "Koli: 4 × 5 L. Raf ömrü 24 ay."),
        new("TKS-PAMUK", "Pamuk ipliği Ne 30/1 penye", "Kilogram", "520523000000", "Kolide 24 bobin; bobin 1,89 kg."),
        new("TKS-POLY", "Polyester elyaf (kesik, 1,4 dtex)", "Kilogram", "550320000000", "250 kg balya."),
        new("TKS-KUMAS", "Pamuklu dokuma kumaş (top, 100 m)", "Piece", "520839000000", "150 cm en; her top ayrı ambalajlı."),
        new("OTO-FREN", "Fren diski (ön, havalandırmalı)", "Piece", "870830910000", "Palette 400 adet."),
        new("OTO-AMOR", "Amortisör (ön, gazlı)", "Piece", "870880350000", "Palette 300 adet."),
        new("OTO-RULMAN", "Konik makaralı rulman", "Piece", "848220000000", "Kolide 50 adet."),
        new("OTO-KABLO", "Motor kablo demeti", "Piece", "854430000000", "Kolide 50 adet."),
        new("OTO-BALATA", "Fren balatası seti (eski seri)", "Box", "870830100000", "Üretimden kalktı; yeni giriş yapılmıyor.", Active: false),
    ];

    /// <summary>Örnek GTİP cetveli: stok kartlarındaki kodlar ve aynı fasıllardan birkaç komşu kod.</summary>
    private static readonly (string Code, string Description, string Unit)[] GtipCatalog =
    [
        ("090111000000", "Kahve (kavrulmamış, kafeini alınmamış)", "kg"),
        ("090121000000", "Kahve (kavrulmuş, kafeini alınmamış)", "kg"),
        ("150920000000", "Naturel sızma zeytinyağı", "kg"),
        ("150990000000", "Diğer zeytinyağı ve fraksiyonları", "kg"),
        ("180500000000", "Kakao tozu (ilave şeker veya diğer tatlandırıcı maddeler içermeyen)", "kg"),
        ("180610150000", "Kakao tozu (sakaroz içermeyen veya %5'ten az içeren)", "kg"),
        ("290512000000", "Propan-1-ol (propil alkol) ve propan-2-ol (izopropil alkol)", "kg"),
        ("320611000000", "Titan dioksit esaslı pigmentler (kuru madde üzerinden %80 veya daha fazla titan dioksit içeren)", "kg"),
        ("390110900000", "Polietilen (özgül kütlesi 0,94'ten az, diğerleri)", "kg"),
        ("390120900000", "Polietilen (özgül kütlesi 0,94 veya daha fazla, diğerleri)", "kg"),
        ("390210000000", "Polipropilen (ilk şekillerde)", "kg"),
        ("520523000000", "Pamuk ipliği (penyelenmiş liflerden, tek kat, 192,31 - 232,56 desiteks)", "kg"),
        ("520839000000", "Pamuklu mensucat (boyanmış, diğer dokuma)", "m2"),
        ("550320000000", "Poliesterlerden sentetik devamsız lifler (karde edilmemiş, penyelenmemiş)", "kg"),
        ("848220000000", "Konik makaralı rulmanlar (konik makaralı ve yuvalı takımlar dahil)", "adet"),
        ("854430000000", "Ateşleme kablo takımları ve taşıtlarda kullanılan diğer kablo takımları", "adet"),
        ("870830100000", "Frenler ve servo-frenler ile bunların aksam ve parçaları (montaj sanayii için)", "adet"),
        ("870830910000", "Disk frenler için aksam ve parçalar", "adet"),
        ("870880350000", "Amortisörler", "adet"),
    ];

    private static readonly DeclarationRow[] Declarations =
    [
        new(4127, 150, DemoMasterData.BosforKimya, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-0871", "Güney Kore ve Hollanda menşeli polimer granül; 3 × 40' konteyner."),
        new(4388, 75, DemoMasterData.BosforKimya, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1204", "Pigment ve izopropil alkol; alkol ADR kapsamındadır."),
        new(4502, 60, DemoMasterData.AnkaGida, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1318", "Kakao tozu ve çiğ kahve; Tarım ve Orman kontrol belgesi ektedir."),
        new(4611, 50, DemoMasterData.EgeTekstil, "Cancelled", "Gebze Gümrük Müdürlüğü", "SGM-2026-1377", "Mükerrer tescil nedeniyle iptal edildi; geçerli beyanname bir sonraki kayıttır."),
        new(4719, 40, DemoMasterData.EgeTekstil, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1452", "Pamuk ipliği ve polyester elyaf; dahilde işleme izin belgesi kapsamında çekilecek."),
        new(4853, 25, DemoMasterData.MarmaraOtomotiv, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1583", "Otomotiv yedek parçaları (JIT çekiş; haftalık kısmi çıkış)."),
        new(4990, 8, DemoMasterData.MarmaraOtomotiv, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1691", "Kablo demeti; ikinci araç yolda, kalan miktar bekleniyor."),
        new(5034, 3, DemoMasterData.AnkaGida, "Draft", "Gebze Gümrük Müdürlüğü", "SGM-2026-1722", "Taslak: gemi varışı bekleniyor, tescil sonrası güncellenecek.", WithBroker: false),
        new(932, 30, DemoMasterData.BosforKimya, "Registered", "Gebze Gümrük Müdürlüğü", "SGM-2026-1540", "Antrepodan kısmi çekiş: 20 ton HDPE serbest dolaşıma girdi.", FreeCirculation: true),
    ];

    private static readonly DeclarationLineRow[] DeclarationLines =
    [
        new(4127, 1, "KMY-HDPE", "Yüksek yoğunluklu polietilen granül, 25 kg torba", "Pallet", 40, 50_800m, 50_000m, "KR", 50_000m, "Kilogram"),
        new(4127, 2, "KMY-PP", "Polipropilen granül, 25 kg torba", "Pallet", 20, 25_400m, 25_000m, "NL", 25_000m, "Kilogram"),
        new(4388, 1, "KMY-TIO2", "Titanyum dioksit pigment, 25 kg torba", "Pallet", 18, 18_450m, 18_000m, "CN", 18_000m, "Kilogram"),
        new(4388, 2, "KMY-IPA", "İzopropil alkol, 160 kg çelik varil", "Drum", 80, 14_400m, 12_800m, "DE", 80m, "Piece"),
        new(4502, 1, "GDA-KAKAO", "Kakao tozu, 25 kg çuval", "Sack", 400, 10_120m, 10_000m, "NL", 10_000m, "Kilogram"),
        new(4502, 2, "GDA-KAHVE", "Çiğ kahve çekirdeği, 60 kg jüt çuval", "Sack", 300, 18_150m, 18_000m, "BR", 18_000m, "Kilogram"),
        new(4611, 1, "TKS-PAMUK", "Pamuk ipliği Ne 30/1, bobin", "Box", 330, 15_900m, 15_000m, "IN", 15_000m, "Kilogram"),
        new(4719, 1, "TKS-PAMUK", "Pamuk ipliği Ne 30/1, bobin", "Box", 330, 15_900m, 15_000m, "IN", 15_000m, "Kilogram"),
        new(4719, 2, "TKS-POLY", "Polyester elyaf, 250 kg balya", "Pallet", 50, 12_650m, 12_500m, "CN", 12_500m, "Kilogram"),
        new(4853, 1, "OTO-FREN", "Fren diski, ön", "Pallet", 12, 9_840m, 9_600m, "DE", 4_800m, "Piece"),
        new(4853, 2, "OTO-AMOR", "Amortisör, ön", "Pallet", 10, 6_300m, 6_000m, "IT", 3_000m, "Piece"),
        new(4853, 3, "OTO-RULMAN", "Konik makaralı rulman", "Box", 240, 2_950m, 2_880m, "JP", 12_000m, "Piece"),
        new(4990, 1, "OTO-KABLO", "Motor kablo demeti", "Box", 150, 1_980m, 1_875m, "CN", 7_500m, "Piece"),
        new(5034, 1, "GDA-KAKAO", "Kakao tozu, 25 kg çuval", "Sack", 200, 5_060m, 5_000m, "NL", 5_000m, "Kilogram"),
        new(932, 1, "KMY-HDPE", "Yüksek yoğunluklu polietilen granül, 25 kg torba", "Pallet", 16, 20_320m, 20_000m, "KR", 20_000m, "Kilogram"),
    ];

    private static readonly LotRow[] Lots =
    [
        new("ANT-26-0001", "KMY-HDPE", DemoMasterData.BosforKimya, "4127/1", "HDPE granül; üretici parti no HD-25-11872."),
        new("ANT-26-0002", "KMY-PP", DemoMasterData.BosforKimya, "4127/2", "PP granül; üretici parti no PP-25-40317."),
        new("ANT-26-0003", "KMY-TIO2", DemoMasterData.BosforKimya, "4388/1", "Titanyum dioksit; üretici parti no R-996-2604."),
        new("ANT-26-0004", "KMY-IPA", DemoMasterData.BosforKimya, "4388/2", "İzopropil alkol variller; ADR sınıf 3."),
        new("ANT-26-0005", "GDA-KAKAO", DemoMasterData.AnkaGida, "4502/1", "Kakao tozu; son tüketim tarihi 2028."),
        new("ANT-26-0006", "GDA-KAHVE", DemoMasterData.AnkaGida, "4502/2", "Çiğ kahve; Santos NY2 17/18."),
        new("ANT-26-0007", "TKS-PAMUK", DemoMasterData.EgeTekstil, "4719/1", "Pamuk ipliği; dahilde işleme kapsamında."),
        new("ANT-26-0008", "TKS-POLY", DemoMasterData.EgeTekstil, "4719/2", "Polyester elyaf balyaları."),
        new("ANT-26-0009", "OTO-FREN", DemoMasterData.MarmaraOtomotiv, "4853/1", "Fren diski; JIT çekiş."),
        new("ANT-26-0010", "OTO-AMOR", DemoMasterData.MarmaraOtomotiv, "4853/2", "Amortisör; JIT çekiş."),
        new("ANT-26-0011", "OTO-RULMAN", DemoMasterData.MarmaraOtomotiv, "4853/3", "Rulman kolileri."),
        new("ANT-26-0012", "OTO-KABLO", DemoMasterData.MarmaraOtomotiv, "4990/1", "Kablo demeti; ilk araç teslim alındı, kalanı yolda."),
        new("TUZ-26-0001", "GDA-ZYT", DemoMasterData.AnkaGida, null, "Yerli üretim zeytinyağı; zincir market dağıtım stoğu."),
        new("TUZ-26-0002", "GDA-KAKAO", DemoMasterData.AnkaGida, null, "Antrepodan çekilip millileştirilen kakao tozu."),
        new("TUZ-26-0003", "TKS-KUMAS", DemoMasterData.EgeTekstil, null, "İhracat öncesi konsolidasyon; top kumaş."),
        new("TUZ-26-0004", "OTO-FREN", DemoMasterData.MarmaraOtomotiv, null, "Yurt içi bayi dağıtım stoğu."),
        new("TUZ-26-0005", "KMY-HDPE", DemoMasterData.BosforKimya, "932/1", "Serbest dolaşıma giren 20 ton HDPE; müşteri sevkleri buradan."),
        new("TUZ-26-0006", "OTO-AMOR", DemoMasterData.MarmaraOtomotiv, null, "Kampanya stoğu; tamamı sevk edildi."),
    ];

    // Sıra önemlidir: bakiye hareketle birlikte türetilir, çıkış bakiyeyi aşamaz. Lokasyon anahtarı "TESİS:KOD".
    private static readonly MovementRow[] Movements =
    [
        // Bosfor Kimya: antrepoya giriş, raflara yerleştirme, kısmi çekiş (serbest dolaşım) ve serbest depoya aktarım.
        new("Receipt", "ANT-26-0001", null, "GBZ:GBZ-K-01", 50_000m, "GK-2026-0101"),
        new("Transfer", "ANT-26-0001", "GBZ:GBZ-K-01", "GBZ:GBZ-A-01-1", 20_000m, "TR-2026-0101"),
        new("Transfer", "ANT-26-0001", "GBZ:GBZ-K-01", "GBZ:GBZ-A-01-2", 20_000m, "TR-2026-0102"),
        new("Transfer", "ANT-26-0001", "GBZ:GBZ-K-01", "GBZ:GBZ-A-02-1", 10_000m, "TR-2026-0103"),
        new("Receipt", "ANT-26-0002", null, "GBZ:GBZ-K-02", 25_000m, "GK-2026-0102"),
        new("Transfer", "ANT-26-0002", "GBZ:GBZ-K-02", "GBZ:GBZ-A-02-2", 25_000m, "TR-2026-0104"),
        new("Receipt", "ANT-26-0003", null, "GBZ:GBZ-B-01-1", 18_000m, "GK-2026-0120", "deniz"),
        new("Receipt", "ANT-26-0004", null, "GBZ:GBZ-C-01-1", 80m, "GK-2026-0121", "deniz"),
        new("Transfer", "ANT-26-0004", "GBZ:GBZ-C-01-1", "GBZ:GBZ-C-01-2", 40m, "TR-2026-0110"),
        new("Issue", "ANT-26-0001", "GBZ:GBZ-A-01-1", null, 20_000m, "CK-2026-0201 (26410300IM000932)", "ayse"),
        new("Receipt", "TUZ-26-0005", null, "TUZ:Z-01", 20_000m, "GK-2026-0110"),
        new("Issue", "TUZ-26-0005", "TUZ:Z-01", null, 8_000m, "SVK-2026-0310"),
        new("Issue", "ANT-26-0004", "GBZ:GBZ-C-01-1", null, 16m, "CK-2026-0205"),

        // Anka Gıda
        new("Receipt", "ANT-26-0005", null, "GBZ:GBZ-B-02-1", 10_000m, "GK-2026-0130"),
        new("Receipt", "ANT-26-0006", null, "GBZ:GBZ-B-02-2", 18_000m, "GK-2026-0132"),
        new("Issue", "ANT-26-0005", "GBZ:GBZ-B-02-1", null, 4_000m, "CK-2026-0210", "ayse"),
        new("Receipt", "TUZ-26-0002", null, "TUZ:A-01-1", 4_000m, "GK-2026-0131"),
        new("Issue", "TUZ-26-0002", "TUZ:A-01-1", null, 1_500m, "SVK-2026-0320"),
        new("Receipt", "TUZ-26-0001", null, "TUZ:S-01-1", 1_200m, "GK-2026-0170"),
        new("Receipt", "TUZ-26-0001", null, "TUZ:S-01-2", 800m, "GK-2026-0171"),
        new("Issue", "TUZ-26-0001", "TUZ:S-01-1", null, 450m, "SVK-2026-0330"),

        // Ege Tekstil
        new("Receipt", "ANT-26-0007", null, "GBZ:GBZ-B-03-1", 9_000m, "GK-2026-0140", "deniz"),
        new("Receipt", "ANT-26-0007", null, "GBZ:GBZ-B-03-2", 6_000m, "GK-2026-0141", "deniz"),
        new("Receipt", "ANT-26-0008", null, "GBZ:GBZ-B-04-1", 12_500m, "GK-2026-0142", "deniz"),
        new("Issue", "ANT-26-0007", "GBZ:GBZ-B-03-2", null, 2_500m, "CK-2026-0215"),
        new("Receipt", "TUZ-26-0003", null, "TUZ:B-01-1", 320m, "GK-2026-0180"),
        new("Transfer", "TUZ-26-0003", "TUZ:B-01-1", "TUZ:B-02-1", 120m, "TR-2026-0130"),
        new("Issue", "TUZ-26-0003", "TUZ:B-01-1", null, 60m, "SVK-2026-0335"),
        new("Issue", "TUZ-26-0003", "TUZ:B-01-1", null, 5m, "HS-2026-0001", "burak", "Damage"),

        // Marmara Otomotiv
        new("Receipt", "ANT-26-0009", null, "GBZ:GBZ-A-03-1", 4_800m, "GK-2026-0150"),
        new("Receipt", "ANT-26-0010", null, "GBZ:GBZ-A-03-2", 3_000m, "GK-2026-0151"),
        new("Receipt", "ANT-26-0011", null, "GBZ:GBZ-A-04-1", 12_000m, "GK-2026-0152"),
        new("Issue", "ANT-26-0009", "GBZ:GBZ-A-03-1", null, 1_200m, "CK-2026-0220"),
        new("Issue", "ANT-26-0011", "GBZ:GBZ-A-04-1", null, 3_000m, "CK-2026-0221"),
        new("Transfer", "ANT-26-0011", "GBZ:GBZ-A-04-1", "GBZ:GBZ-A-04-2", 4_000m, "TR-2026-0120"),
        new("Receipt", "ANT-26-0012", null, "GBZ:GBZ-K-02", 4_500m, "GK-2026-0160"),
        new("Receipt", "ANT-26-0012", null, "GBZ:GBZ-K-01", 300m, "GK-2026-0161"),
        new("Correction", "ANT-26-0012", null, null, 0m, "DZ-2026-0001 (GK-2026-0161 mükerrer okutma)", "burak", "Count", Reverses: "GK-2026-0161"),
        new("Receipt", "TUZ-26-0004", null, "TUZ:A-02-1", 1_200m, "GK-2026-0190"),
        new("Transfer", "TUZ-26-0004", "TUZ:A-02-1", "TUZ:R-01", 400m, "TR-2026-0140"),
        new("Issue", "TUZ-26-0004", "TUZ:R-01", null, 400m, "SVK-2026-0340"),
        new("Receipt", "TUZ-26-0004", null, "TUZ:A-02-2", 24m, "IA-2026-0001", "burak", "Return"),
        new("Receipt", "TUZ-26-0006", null, "TUZ:A-03-1", 600m, "GK-2026-0195"),
        new("Issue", "TUZ-26-0006", "TUZ:A-03-1", null, 600m, "SVK-2026-0345"),
    ];
}
