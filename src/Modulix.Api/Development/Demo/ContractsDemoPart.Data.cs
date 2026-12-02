namespace Modulix.Api.Development.Demo;

/// <summary>Sözleşmenin örnek veride bırakılacağı aşama; her aşama öncekilerin adımlarını da içerir.</summary>
public enum DemoContractStage
{
    Draft,
    CancelledDraft,
    InReview,
    Ready,
    PendingApproval,
    ApprovalRejected,
    ReturnedForChanges,
    Approved,
    SignaturePending,
    PartiallySigned,
    SignatureDeclined,
    SignatureCancelled,
    Signed,
}

/// <summary>Sözleşme kalemi. Period: Monthly, Quarterly, Yearly (yinelenen bedel) ya da null (tek seferlik).</summary>
public sealed record DemoContractLine(string Name, decimal Quantity, string Unit, decimal UnitPrice, string? Period = null, decimal TaxRate = 20m, decimal Discount = 0m, string Kind = "Service");

/// <summary>
/// Taahhüt. <see cref="FirstDueDay"/> sözleşme başlangıcından ilk son tarihe gün sayısıdır. Geçmişteki ilk <see cref="Completed"/> dönem
/// son tarihinde tamamlanır (ölçülüyse <see cref="Actuals"/> değerleriyle); sonraki açık dönem After ile feragat edilir (Waive) ya da
/// taahhüt iptal edilir (Cancel); dokunulmayan gecikmiş dönem değerlendirmede ihlale düşer.
/// </summary>
public sealed record DemoCommitment(
    string Title, string Category, string Obligor, string ResponsibleKey, string? Recurrence, int FirstDueDay, int Completed, string? Consequence = null)
{
    public int GraceDays { get; init; }

    public int EscalateAfterDays { get; init; }

    public string? Metric { get; init; }

    public string? Unit { get; init; }

    public string? Direction { get; init; }

    public decimal? Target { get; init; }

    public decimal? Tolerance { get; init; }

    public decimal[] Actuals { get; init; } = [];

    public bool Evidence { get; init; }

    public string? After { get; init; }

    public string? AfterReason { get; init; }
}

/// <summary>
/// Örnek sözleşme. <see cref="StartDay"/> bugüne göre gün farkı; <see cref="TermMonths"/> 0 ise belirsiz sürelidir.
/// Signature: Manual (imzalı nüsha doğrulanır) ya da Provider (simülasyon sağlayıcısı). After: Terminate, TerminatePlanned,
/// DeclineRenewal, RenewalDraft, Revise (gerekçe <see cref="AfterReason"/>).
/// </summary>
public sealed record DemoContract(
    string Party, string Title, string Type, string OwnerKey, DemoContractStage Stage, int StartDay, int TermMonths, string Description, DemoContractLine[] Lines)
{
    public string Currency { get; init; } = "TRY";

    public string PaymentTerms { get; init; } = "Aylık fatura, fatura tarihinden itibaren 30 gün vadeli";

    public string RenewalMode { get; init; } = "None";

    public int? NoticeDays { get; init; }

    public string Confidentiality { get; init; } = "Internal";

    public bool NonStandard { get; init; }

    public string Risk { get; init; } = "Low";

    public string Signature { get; init; } = "Manual";

    public string? StageNote { get; init; }

    public bool FromQuote { get; init; }

    public bool Individual { get; init; }

    /// <summary>Onay adımını asıl onaylayan yerine vekili verir (vekâlet kaydı bölümde tanımlıdır).</summary>
    public bool DelegatedApproval { get; init; }

    /// <summary>Onay bekleyen sözleşmede verilecek onay sayısı (çok adımlı onayda ilk adım tamam, ikinci bekliyor).</summary>
    public int ApprovalsGiven { get; init; }

    public DemoCommitment[] Commitments { get; init; } = [];

    public string? After { get; init; }

    public string? AfterReason { get; init; }
}

public sealed partial class ContractsDemoPart
{
    private const string Sales = "can";
    private const string Purchasing = "burak";

    /// <summary>Şablonlar: (ad, sözleşme türü, kullanım kapsamı, açıklama, konu başlığı, özel maddeler).</summary>
    private static readonly (string Name, string? Type, string Scope, string Description, string Heading, string[] Clauses)[] Templates =
    [
        ("Taşıma hizmet sözleşmesi", "Service", "Yurt içi ve uluslararası karayolu taşıma", "Müşterilerle yapılan taşıma hizmet sözleşmeleri için standart metin.", "TAŞIMA HİZMET SÖZLEŞMESİ",
        [
            "Taşıyıcı, yükü teslim aldığı andan teslim ettiği ana kadar Türk Ticaret Kanunu ve CMR hükümleri çerçevesinde sorumludur.",
            "Yükleme ve boşaltmada dört saati aşan bekleme süreleri için bekleme ücreti uygulanır.",
            "Akaryakıt fiyatındaki %5'i aşan değişiklikler birim fiyatlara fiyat farkı olarak yansıtılır.",
        ]),
        ("Antrepo ve depolama hizmet sözleşmesi", "Service", "Antrepo, soğuk hava ve raflı depolama", "Depolama ve elleçleme hizmetleri için standart metin.", "DEPOLAMA HİZMET SÖZLEŞMESİ",
        [
            "Depolanan ürünler depo yönetim sisteminde palet bazında izlenir; stok mutabakatı her ay sonunda yapılır.",
            "Ürünlerin emtia sigortası müşteriye, depo sorumluluk sigortası hizmet verene aittir.",
            "Aylık faturaya esas palet sayısı, ay içindeki en yüksek doluluk üzerinden hesaplanır.",
        ]),
        ("Çerçeve hizmet sözleşmesi", "Framework", "Birden çok hizmet kalemini kapsayan çerçeve anlaşmalar", "Taşıma ve depolamayı birlikte kapsayan çerçeve sözleşme metni.", "ÇERÇEVE HİZMET SÖZLEŞMESİ",
        [
            "Bu sözleşme çerçeve niteliğindedir; her iş siparişi ayrıca teyit edilir ve bu sözleşmenin eki sayılır.",
            "Tehlikeli madde taşımaları ADR mevzuatına ve tarafların tehlikeli madde güvenlik danışmanlarının talimatlarına uygun yürütülür.",
        ]),
        ("Tedarik ve taşeron sözleşmesi", "Purchase", "Tedarikçi ve alt yüklenici sözleşmeleri", "Akaryakıt, sigorta, taşeron taşıyıcı ve benzeri alımlar için metin.", "TEDARİK SÖZLEŞMESİ",
        [
            "Tedarikçi, hizmeti yürürlükteki mevzuata ve alıcının operasyon talimatlarına uygun sunar.",
            "Alt yüklenici araçları geçerli muayene, K yetki belgesi ve zorunlu sigortalara sahip olmak zorundadır.",
        ]),
        ("Personel iş sözleşmesi", "Employment", "Sürücü ve depo personeli", "4857 sayılı İş Kanunu kapsamındaki iş sözleşmeleri için metin.", "İŞ SÖZLEŞMESİ",
        [
            "Çalışma süreleri, ara dinlenmeleri ve sürüş süreleri ilgili mevzuata (takograf yönetmeliği dahil) uygun düzenlenir.",
            "İşçi, işverene ve müşterilerine ait ticari bilgileri sözleşme süresince ve sonrasında gizli tutar.",
        ]),
        ("Gizlilik sözleşmesi", "Nda", "Teklif ve proje öncesi bilgi paylaşımı", "Karşılıklı gizlilik taahhüdü metni.", "KARŞILIKLI GİZLİLİK SÖZLEŞMESİ",
        [
            "Taraflar, birbirlerinden edindikleri ticari, teknik ve mali bilgileri yalnızca iş birliğinin değerlendirilmesi amacıyla kullanır.",
            "Gizlilik yükümlülüğü sözleşmenin sona ermesinden itibaren üç yıl devam eder.",
        ]),
    ];

    private static readonly DemoCommitment OnTime = new(
        "Zamanında teslimat oranı", "ServiceLevel", "Provider", "burak", "Monthly", 30, 4, "Hedefin altında kalan ayda fatura tutarının %2'si kadar hizmet kredisi tanınır.")
    {
        GraceDays = 5, EscalateAfterDays = 3, Metric = "Zamanında teslimat oranı", Unit = "%", Direction = "AtLeast", Target = 95m, Tolerance = 1m,
        Actuals = [97.4m, 96.1m, 92.3m, 98.0m],
    };

    private static readonly DemoCommitment MonthlyReport = new("Aylık performans ve hasar raporu", "Reporting", "Provider", "elif", "Monthly", 35, 5)
    {
        GraceDays = 3, Evidence = true,
    };

    /// <summary>Acme Lojistik'in sözleşmeleri: müşterilerle hizmet, tedarikçilerle alım, personelle iş ve gizlilik sözleşmeleri.</summary>
    private static readonly DemoContract[] Contracts =
    [
        // ---- Satış (müşteri) sözleşmeleri
        new(DemoMasterData.AnkaGida, "Frigorifik taşıma hizmet sözleşmesi", "Service", Sales, DemoContractStage.Signed, -330, 12,
            "Tuzla soğuk deposundan bölge depolarına +2/+8°C frigorifik komple araç taşımaları.",
            [
                new("Frigorifik komple araç taşıma (ortalama sefer bedeli)", 96m, "sefer", 41000m),
                new("Bekleme ücreti (4 saat sonrası, saat başı)", 40m, "saat", 950m),
            ])
        {
            RenewalMode = "Manual", NoticeDays = 30, DelegatedApproval = true, Commitments = [OnTime, MonthlyReport],
            After = "RenewalDraft",
        },
        new(DemoMasterData.BosforKimya, "ADR'li taşıma ve antrepo depolama çerçeve sözleşmesi", "Framework", Sales, DemoContractStage.Signed, -200, 24,
            "Sınıf 3 ve sınıf 8 kimyasalların ADR'li taşıması ve antrepoda depolanması.",
            [
                new("ADR'li komple araç taşıma (ortalama sefer bedeli)", 60m, "sefer", 62000m),
                new("Antrepo depolama: ADR sınıf 3 (palet/ay)", 60m, "palet", 1450m, "Monthly"),
                new("Elleçleme (giriş/çıkış)", 720m, "palet", 180m, Discount: 5m),
            ])
        {
            RenewalMode = "Manual", NoticeDays = 90, Confidentiality = "Confidential", NonStandard = true, Risk = "High", Signature = "Provider",
            PaymentTerms = "Aylık fatura, fatura tarihinden itibaren 45 gün vadeli; gecikmede aylık %3 vade farkı",
            Commitments =
            [
                new("ADR uygunluk denetim raporu", "Reporting", "Provider", "burak", "Quarterly", 90, 1) { GraceDays = 10, EscalateAfterDays = 5, Evidence = true },
                new("Tehlikeli madde sorumluluk sigortası poliçesi", "Documents", "Provider", "deniz", null, 15, 1) { Evidence = true },
                new("Asgari aylık depolama hacmi", "Other", "Customer", Sales, "Monthly", 30, 3, "Asgari hacmin altında kalan palet için boş palet yeri bedeli faturalanır.")
                {
                    Metric = "Depolanan palet", Unit = "palet", Direction = "AtLeast", Target = 50m, Actuals = [58m, 61m, 47m],
                    After = "Waive", AfterReason = "Müşterinin planlı üretim duruşu nedeniyle bu dönem için asgari hacim şartı aranmadı.",
                },
            ],
        },
        new(DemoMasterData.EgeTekstil, "Antrepo depolama hizmet sözleşmesi", "Service", Sales, DemoContractStage.Signed, -365, 12,
            "İhracat öncesi mamul kumaş ve hazır giyim ürünlerinin antrepoda depolanması.",
            [
                new("Antrepo depolama (palet/ay)", 120m, "palet", 9.5m, "Monthly"),
                new("Gümrük işlemleri koordinasyonu (dosya)", 60m, "dosya", 85m),
            ])
        {
            Currency = "EUR", RenewalMode = "Automatic", NoticeDays = 30, Signature = "Provider",
        },
        new(DemoMasterData.MarmaraOtomotiv, "JIT milk-run taşıma sözleşmesi", "Service", Sales, DemoContractStage.Signed, 30, 12,
            "Yan sanayi tedarikçilerinden günlük milk-run toplama ve montaj hattına JIT teslimat.",
            [
                new("Milk-run toplama turu: Nilüfer OSB–Gebze", 22m, "Sefer", 14800m, "Monthly"),
                new("Acil ekspres sevkiyat (panelvan)", 4m, "Sefer", 9500m),
            ])
        {
            FromQuote = true, RenewalMode = "Manual", NoticeDays = 60,
            Commitments = [new("Operasyon başlangıç toplantısı ve rota onayı", "Other", "Both", "burak", null, 0, 0)],
        },
        new(DemoMasterData.MarmaraOtomotiv, "Yedek parça depolama sözleşmesi", "Service", Sales, DemoContractStage.PartiallySigned, 15, 12,
            "Yedek parçaların raflı depolanması, sipariş toplama ve bayi sevkiyatına hazırlık.",
            [
                new("Raflı depolama (palet/ay)", 150m, "palet", 890m, "Monthly"),
                new("Sipariş toplama ve sevk hazırlığı", 600m, "adet", 42m, "Monthly"),
            ]),
        new(DemoMasterData.AnkaGida, "Soğuk hava deposu kiralama sözleşmesi", "Service", Sales, DemoContractStage.SignaturePending, 10, 12,
            "+4°C soğuk hava deposunda 80 palet yeri kiralama ve elleçleme.",
            [
                new("Soğuk hava deposu palet yeri (+4°C, palet/ay)", 80m, "palet", 1150m, "Monthly"),
                new("Elleçleme (giriş/çıkış)", 320m, "palet", 165m),
            ])
        {
            Signature = "Provider", RenewalMode = "Manual", NoticeDays = 30,
        },
        new(DemoMasterData.EgeTekstil, "Yurt içi dağıtım hizmet sözleşmesi", "Service", Sales, DemoContractStage.PendingApproval, 20, 12,
            "Ege ve Marmara bölgesindeki bayilere parsiyel dağıtım.",
            [new("Parsiyel dağıtım (sevkiyat başı)", 1200m, "sevkiyat", 2350m)])
        {
            ApprovalsGiven = 1,
        },
        new(DemoMasterData.BosforKimya, "2027 ADR taşıma programı sözleşmesi", "Service", Sales, DemoContractStage.Approved, 30, 12,
            "Dilovası–Aliağa hattında ayda iki ADR'li komple araç seferi.",
            [new("ADR'li komple araç taşıma: Dilovası–Aliağa", 24m, "sefer", 46500m)])
        {
            Risk = "Medium",
        },
        new(DemoMasterData.AnadoluElektronik, "E-ticaret depolama ve dağıtım sözleşmesi", "Service", Sales, DemoContractStage.Draft, 45, 12,
            "E-ticaret siparişleri için depolama, toplama-paketleme ve kargo entegrasyonu.",
            [
                new("Raflı depolama (palet/ay)", 200m, "palet", 820m, "Monthly"),
                new("Toplama ve paketleme (sipariş başı)", 4000m, "adet", 18.5m, "Monthly"),
            ]),
        new(DemoMasterData.ToroslarTarim, "Sezonluk narenciye taşıma sözleşmesi", "Service", Sales, DemoContractStage.InReview, 25, 5,
            "Hasat sezonunda Mersin'den İstanbul ve Ankara hallerine frigorifik taşıma.",
            [new("Frigorifik komple araç taşıma: Mersin–İstanbul", 80m, "sefer", 58000m, Discount: 4m)]),
        new(DemoMasterData.DeltaYapi, "Şantiye malzemesi taşıma sözleşmesi", "Service", Sales, DemoContractStage.Ready, 14, 8,
            "Ankara şantiyelerine demir, kalıp ve hazır eleman taşıması.",
            [new("Açık kasa komple araç taşıma (Ankara içi)", 150m, "sefer", 7800m)]),
        new(DemoMasterData.KuzeyMobilya, "Mobilya dağıtım hizmet sözleşmesi", "Service", Sales, DemoContractStage.Signed, -400, 12,
            "Kayseri fabrikasından bayi mağazalarına mobilya dağıtımı.",
            [new("Kapalı kasa komple araç taşıma (bayi dağıtımı)", 110m, "sefer", 19500m)]),
        new(DemoMasterData.AnkaGida, "Mağaza dağıtım pilot sözleşmesi", "Service", Sales, DemoContractStage.SignatureDeclined, 20, 6,
            "Marmara bölgesi mağazalarına antrepo çıkışlı dağıtım pilotu.",
            [new("Parsiyel dağıtım: Marmara bölgesi", 180m, "sefer", 2600m)])
        {
            Signature = "Provider", StageNote = "Birim fiyatlarda revizyon talep ediyoruz; mevcut hâliyle imzalanmayacak.",
        },
        new(DemoMasterData.DeltaYapi, "Vinçli araç kiralama sözleşmesi", "Service", Sales, DemoContractStage.ApprovalRejected, 10, 6,
            "Şantiyede vinçli araç (hiyap) ile malzeme indirme ve yerleştirme.",
            [new("Vinçli araç kiralama (operatörlü, gün)", 180m, "gün", 16500m)])
        {
            PaymentTerms = "Aylık fatura, fatura tarihinden itibaren 90 gün vadeli", NonStandard = true,
            StageNote = "90 gün vade kabul edilemez; ödeme koşulu en fazla 45 gün olacak şekilde yeniden görüşülmeli.",
        },
        new(DemoMasterData.ToroslarTarim, "Soğuk zincir taşıma ön sözleşmesi", "Service", Sales, DemoContractStage.CancelledDraft, 60, 3,
            "Erken sezon ürünleri için ön anlaşma taslağı.",
            [new("Frigorifik komple araç taşıma: Mersin–Ankara", 20m, "sefer", 44000m)])
        {
            StageNote = "Müşteri sezonluk sözleşmeyle ilerlemeye karar verdi; ön sözleşmeye gerek kalmadı.",
        },
        new(DemoMasterData.AnadoluElektronik, "Karşılıklı gizlilik sözleşmesi", "Nda", Sales, DemoContractStage.Signed, -20, 24,
            "Depo ve dağıtım projesi öncesinde paylaşılacak hacim, fiyat ve süreç bilgilerinin gizliliği.",
            [new("Gizlilik yükümlülüğü (bedelsiz)", 1m, "adet", 0m, TaxRate: 0m, Kind: "Text")])
        {
            Confidentiality = "Confidential", Signature = "Provider", PaymentTerms = "Bu sözleşme bedelsizdir; taraflar birbirinden ücret talep etmez",
        },

        // ---- Satın alma (tedarikçi) sözleşmeleri
        new(DemoMasterData.YildizNakliyat, "Taşeron taşıyıcı çerçeve sözleşmesi", "Purchase", Purchasing, DemoContractStage.Signed, -310, 12,
            "Yoğun dönemlerde Çukurova ve Güneydoğu hatlarında taşeron araç temini.",
            [new("Taşeron komple araç seferi (ortalama)", 140m, "sefer", 23500m)])
        {
            RenewalMode = "Manual", NoticeDays = 30,
            Commitments =
            [
                new("Araç muayene, yetki belgesi ve sigorta evrakı güncellemesi", "Documents", "Customer", Purchasing, "Quarterly", 80, 1) { GraceDays = 7, Evidence = true },
                new("Sürücü SRC ve psikoteknik belgeleri", "Documents", "Customer", Purchasing, null, 20, 0)
                {
                    After = "Cancel", AfterReason = "Belgeler araç evrakı taahhüdüyle birlikte izlenecek; mükerrer taahhüt kapatıldı.",
                },
            ],
        },
        new(DemoMasterData.PetroYakit, "Akaryakıt tedarik sözleşmesi", "Purchase", Purchasing, DemoContractStage.Signed, -300, 12,
            "Filo araçları için istasyon ve tanker dolumlu motorin tedariki; pompa fiyatı üzerinden iskonto.",
            [new("Motorin (aylık tahmini 45.000 L, pompa fiyatından %4 iskontolu)", 540000m, "litre", 44.80m, Discount: 4m)])
        {
            RenewalMode = "Manual", NoticeDays = 30, Risk = "Medium",
            Commitments =
            [
                new("Asgari aylık alım", "Other", "Customer", "deniz", "Monthly", 30, 6, "Asgari alımın altında kalan ayda iskonto oranı %2'ye düşer.")
                {
                    Metric = "Alınan motorin", Unit = "litre", Direction = "AtLeast", Target = 40000m, Tolerance = 1000m,
                    Actuals = [46200m, 44850m, 41300m, 39400m, 47900m, 45100m],
                },
            ],
            After = "DeclineRenewal", AfterReason = "Price",
        },
        new(DemoMasterData.GuvenSigorta, "Filo kasko ve nakliyat sigortası sözleşmesi", "Purchase", "deniz", DemoContractStage.Signed, -90, 12,
            "Çekici ve yarı römork filosu için kasko, taşıyıcı sorumluluk ve emtia nakliyat sigortası.",
            [
                new("Filo kasko primi (24 araç)", 1m, "poliçe", 268000m, "Yearly", 0m),
                new("Taşıyıcı sorumluluk sigortası (CMR dahil)", 1m, "poliçe", 124000m, "Yearly", 0m),
            ])
        {
            PaymentTerms = "Peşinat %25, kalan dokuz eşit taksit",
            Commitments = [new("Hasar bildirim sürelerine uyum raporu", "Reporting", "Customer", "deniz", "Quarterly", 85, 0) { GraceDays = 10 }],
            After = "Revise", AfterReason = "Filoya dört yeni çekici eklendi; araç listesi ve prim tutarı güncellenecek.",
        },
        new(DemoMasterData.SahinGumruk, "Gümrük müşavirliği hizmet sözleşmesi", "Purchase", Purchasing, DemoContractStage.Signed, -500, 0,
            "İthalat, ihracat ve antrepo beyannamelerinin hazırlanması ve gümrük işlemlerinin takibi.",
            [new("Beyanname hazırlama ve takip (dosya başı)", 40m, "dosya", 3200m, "Monthly")])
        {
            After = "Terminate", AfterReason = "Gümrük işlemleri şirket içi kadroya alındı; karşılıklı anlaşmayla sona erdirildi.",
        },
        new(DemoMasterData.YildizNakliyat, "Sezonluk ek araç tedarik sözleşmesi", "Purchase", Purchasing, DemoContractStage.ReturnedForChanges, 20, 4,
            "Narenciye sezonu için 10 frigorifik araçlık ek kapasite.",
            [new("Frigorifik araç tahsisi (araç/ay)", 10m, "araç", 185000m, "Monthly")])
        {
            StageNote = "Araç yaş sınırı ve soğutucu bakım kayıtları şartı metne eklenmeli.",
        },
        new(DemoMasterData.PetroYakit, "AdBlue tedarik ek sözleşmesi", "Purchase", Purchasing, DemoContractStage.SignatureCancelled, 15, 12,
            "Filo için dökme AdBlue tedariki ve depo sahasına IBC tank yerleşimi.",
            [new("AdBlue (dökme, litre)", 36000m, "litre", 14.20m)])
        {
            Signature = "Provider", StageNote = "Tedarikçi IBC tank kirasını ayrıca fiyatlandırmak istedi; metin yenilenecek.",
        },
        new(DemoMasterData.GuvenSigorta, "Antrepo yangın ve hırsızlık sigortası sözleşmesi", "Purchase", "deniz", DemoContractStage.Signed, -30, 12,
            "Gebze antreposu için yangın, hırsızlık ve üçüncü şahıs mali sorumluluk sigortası.",
            [new("Antrepo yangın paket poliçesi", 1m, "poliçe", 96000m, "Yearly", 0m)])
        {
            After = "TerminatePlanned", AfterReason = "Antrepo yeni tesise taşınıyor; poliçe taşınma tarihinde sonlandırılacak.",
        },

        // ---- Personel sözleşmesi
        new("Kemal Arslan", "Belirsiz süreli iş sözleşmesi: uluslararası tır sürücüsü", "Employment", "zeynep", DemoContractStage.Signed, -220, 0,
            "Uluslararası hatlarda çekici sürücüsü olarak tam zamanlı çalışma; harcırah ve sefer primi şirket yönetmeliğine tabidir.",
            [new("Görev tanımı ve ücret eki (bordroda izlenir)", 1m, "adet", 0m, TaxRate: 0m, Kind: "Text")])
        {
            Individual = true, Confidentiality = "Restricted", PaymentTerms = "Ücret her ayın son iş günü banka hesabına ödenir",
        },
    ];
}
