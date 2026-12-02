using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

// Pazarlama örnek verisinin tabloları. Hedef kitle ana verideki CRM firmaları ve kişileridir; e-posta metinleri Acme Lojistik'in
// gönderebileceği gerçekçi duyurulardır ({{firma|…}} ve {{ad_soyad|…}} alıcıya göre doldurulan değişkenlerdir).
public sealed partial class MarketingDemoPart
{
    private const string TopicCampaigns = "kampanya-duyurulari";
    private const string TopicServices = "hizmet-duyurulari";
    private const string TopicSurveys = "anketler";

    private static readonly (string Key, string Name)[] Topics =
    [
        (TopicCampaigns, "Kampanya ve fırsat duyuruları"),
        (TopicServices, "Yeni hizmet ve tesis duyuruları"),
        (TopicSurveys, "Memnuniyet anketleri"),
    ];

    /// <summary>Pazarlama iznini reddeden kişi (gönderimde "izin yok" nedeniyle atlanır).</summary>
    private const string DeniedAddress = "nihan.ozer@kuzeymobilya.demo";

    /// <summary>Pazarlama izni olan ama anket iletilerini istemeyen kişi.</summary>
    private const string SurveyOptOutAddress = "serkan.yildiz@yildiznakliyat.demo";

    private enum SegmentState
    {
        Draft,
        Published,
        Archived,
    }

    private sealed record SegmentSpec(
        string Code, string Name, string Description, string Target, string Purpose, JsonObject? Condition, SegmentState State,
        (string Member, bool Include, string Reason)[] Members, JsonObject? Revision = null);

    private const string SegAll = "irtibatli-firmalar";
    private const string SegMarmara = "marmara-bolgesi";
    private const string SegCold = "soguk-zincir-adaylari";
    private const string SegSouth = "ege-akdeniz-hatti";
    private const string SegDeciders = "karar-vericiler";

    private static readonly SegmentSpec[] Segments =
    [
        new(SegAll, "İrtibat kişisi olan firmalar", "En az bir irtibat kişisi tanımlı bütün firmalar; genel duyuruların tabanı.", "Company", "Genel duyurular",
            Leaf("crm.company.contacts", "exists"), SegmentState.Published,
            [(DemoMasterData.SahinGumruk, false, "İş ortağı; müşteri duyurularına dahil edilmez")]),
        new(SegMarmara, "Marmara bölgesi firmaları", "İstanbul, Kocaeli ve Bursa'daki firmalar.", "Company", "Bölgesel kampanyalar",
            Or(City("İstanbul"), City("Kocaeli")), SegmentState.Published, [],
            Revision: Or(City("İstanbul"), City("Kocaeli"), City("Bursa"))),
        new(SegCold, "Soğuk zincir adayları", "Satış ekibinin elle seçtiği, sıcaklık kontrollü taşıma ve depolama ihtiyacı olan firmalar.", "Company", "Soğuk zincir hizmeti",
            null, SegmentState.Published,
            [
                (DemoMasterData.AnkaGida, true, "Süt ürünleri; mevcut soğuk zincir müşterisi"),
                (DemoMasterData.ToroslarTarim, true, "Narenciye; hasat döneminde soğuk hava deposu arıyor"),
                (DemoMasterData.BosforKimya, true, "Isı hassasiyetli kimyasallar"),
            ]),
        new(SegSouth, "Ege ve Akdeniz hattı", "İzmir, Mersin ve Adana'daki firmalar.", "Company", "Hat duyuruları",
            Or(City("İzmir"), City("Mersin"), City("Adana")), SegmentState.Published, []),
        new(SegDeciders, "Karar vericiler", "Sözleşme ve fiyat görüşmelerini yürüten yöneticiler.", "Person", "Anket ve üst düzey iletişim",
            null, SegmentState.Published,
            [
                ("selin.aydin@ankagida.demo", true, "Satın alma müdürü"),
                ("tolga.erdem@marmaraotomotiv.demo", true, "Tedarik zinciri müdürü"),
                ("derya.koc@egetekstil.demo", true, "Dış ticaret müdürü"),
                ("murat.sen@bosforkimya.demo", true, "Operasyon müdürü"),
                ("serkan.yildiz@yildiznakliyat.demo", true, "Firma sahibi"),
                ("hasan.yildirim@toroslartarim.demo", true, "Genel müdür"),
            ]),
        new("ic-anadolu", "İç Anadolu firmaları", "Ankara ve Kayseri'deki firmalar; Ankara aktarma merkezi açılınca kullanılacak.", "Company", "Bölgesel kampanyalar",
            Or(City("Ankara"), City("Kayseri")), SegmentState.Draft, []),
        new("fuar-2025-ziyaretcileri", "Logitrans 2025 fuar ziyaretçileri", "2025 fuarında standı ziyaret eden firmalar (eski liste).", "Company", "Fuar takibi",
            null, SegmentState.Archived,
            [
                (DemoMasterData.DeltaYapi, true, "Stant ziyareti"),
                (DemoMasterData.AnadoluElektronik, true, "Stant ziyareti; e-ticaret lojistiği sordu"),
            ]),
    ];

    private static JsonObject Leaf(string field, string op, params string[] values) => new()
    {
        ["field"] = field, ["operator"] = op, ["values"] = new JsonArray([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]),
    };

    private static JsonObject City(string city) => Leaf("crm.company.city", "eq", city);

    private static JsonObject Or(params JsonObject[] items) => new() { ["op"] = "or", ["items"] = new JsonArray([.. items]) };

    /// <summary>Kampanyanın çalıştırmasının getirileceği aşama.</summary>
    private enum RunStage
    {
        None,
        Draft,
        PendingApproval,
        Rejected,
        Scheduled,
        Paused,
        Cancelled,
        Completed,
        CompletedByJob,
    }

    private sealed record CampaignSpec(
        string Code, string Name, string Description, string Purpose, string Target, string RecipientRule, string? Topic, string[] Segments,
        (string Company, bool Include, string Reason)[] Targets, (string Subject, string Body)[] Contents, RunStage Stage, int StartsInDays, int DurationDays,
        decimal? Budget = null, decimal? ActualCost = null, bool TestSend = true, bool Archive = false);

    private const string WelcomeCampaign = "karsilama-serisi";
    private const string Signature = "\n\nSaygılarımızla,\nCan Öztürk\nAcme Lojistik Satış Ekibi\n0216 555 00 20 · satis@acmelojistik.example";

    private static readonly CampaignSpec[] Campaigns =
    [
        new("antrepo-acilis", "Tuzla 2 Gümrüklü Antrepo Açılışı", "12.000 m² kapalı alanlı yeni gümrüklü antreponun açılış duyurusu ve ilk üç ay depolama indirimi.",
            "Yeni tesis duyurusu", "Company", "PrimaryContact", TopicServices, [SegAll],
            [(DemoMasterData.GuvenSigorta, false, "Tedarikçi; pazarlama kapsamı dışında"), (DemoMasterData.PetroYakit, false, "Tedarikçi; pazarlama kapsamı dışında")],
            [
                ("Tuzla 2 Gümrüklü Antrepomuz açıldı",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nTuzla'daki ikinci gümrüklü antrepomuz hizmete girdi. 12.000 m² kapalı alan, 14.500 palet kapasitesi ve 6 rampa ile {{firma|firmanız}} için ithalat ve transit yüklerinizi limana 9 km mesafede depolayabiliriz."
                    + "\n\nAyrıntılar: https://acmelojistik.example/tuzla-2-antrepo" + Signature),
                ("Tuzla 2 Gümrüklü Antrepomuz açıldı: ilk 3 ay depolamada %20 indirim",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nTuzla'daki ikinci gümrüklü antrepomuz hizmete girdi. 12.000 m² kapalı alan, 14.500 palet kapasitesi ve 6 rampa ile {{firma|firmanız}} için ithalat ve transit yüklerinizi limana 9 km mesafede depolayabiliriz."
                    + "\n\n31 Ocak'a kadar yapılan sözleşmelerde ilk üç ay depolama bedelinde %20 indirim uygulanacaktır. Tesisi yerinde görmek isterseniz bu iletiyi yanıtlamanız yeterli."
                    + "\n\nAyrıntılar: https://acmelojistik.example/tuzla-2-antrepo" + Signature),
            ],
            RunStage.Completed, -6, 60, Budget: 45000m, ActualCost: 38500m),
        new("soguk-zincir", "Soğuk Zincir Hizmeti Duyurusu", "+2/+8 °C ve -18 °C sıcaklık kontrollü taşıma ve depolama hizmetinin tanıtımı.",
            "Yeni hizmet tanıtımı", "Company", "AllContacts", TopicServices, [SegCold],
            [(DemoMasterData.MarmaraOtomotiv, true, "Boya ve yapıştırıcı sevkiyatları için ısı kontrollü taşıma sordu")],
            [
                ("Sıcaklık kontrollü taşımada yeni filomuz yolda",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n8 yeni frigorifik aracımız ve Tuzla'daki 2.400 paletlik soğuk hava depomuzla +2/+8 °C ve -18 °C ürünlerinizi kapıdan kapıya, kesintisiz sıcaklık kaydıyla taşıyoruz. Her sefer sonunda sıcaklık raporu e-postanıza gelir."
                    + "\n\n{{firma|Firmanız}} için hat ve hacim bazlı teklif hazırlamamızı isterseniz bu iletiyi yanıtlayabilirsiniz."
                    + "\n\nAyrıntılar: https://acmelojistik.example/soguk-zincir" + Signature),
            ],
            RunStage.CompletedByJob, -2, 45, Budget: 30000m, ActualCost: 12750m),
        new("yil-sonu-tasima", "Yıl Sonu Taşıma Kampanyası", "Aralık ayında verilen komple araç siparişlerinde navlun indirimi.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [SegMarmara], [],
            [
                ("Yıl sonu sevkiyatlarınızda %10 navlun indirimi",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nYıl sonu yoğunluğunda stoklarınızı zamanında yerine ulaştırmak için 15-31 Aralık arasında vereceğiniz komple araç (FTL) siparişlerinde navlun bedelinde %10 indirim uyguluyoruz."
                    + "\n\nKapasite sınırlıdır; araç planlaması için siparişlerinizi en geç üç gün önceden iletmenizi rica ederiz."
                    + "\n\nKampanya koşulları: https://acmelojistik.example/yil-sonu" + Signature),
            ],
            RunStage.Scheduled, 3, 28, Budget: 60000m),
        new("memnuniyet-2026", "2026 Müşteri Memnuniyeti Anketi", "Yıllık hizmet kalitesi anketi; sonuçlar 2027 hizmet planına girdi olacak.",
            "Müşteri deneyimi", "Person", "PrimaryContact", TopicSurveys, [SegDeciders], [],
            [
                ("Hizmetimizi 3 dakikada değerlendirir misiniz?",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n2026 yılında {{firma|firmanız}} ile yaptığımız çalışmaları sizin gözünüzden değerlendirmek istiyoruz. Sekiz soruluk anketimiz yaklaşık üç dakika sürüyor; yanıtlarınız 2027 hizmet planımızı doğrudan etkileyecek."
                    + "\n\nAnket: https://acmelojistik.example/anket-2026\n\nGörüşleriniz için şimdiden teşekkür ederiz.\n\nSaygılarımızla,\nAyşe Yılmaz\nGenel Müdür, Acme Lojistik"),
            ],
            RunStage.PendingApproval, 5, 21),
        new("ege-akdeniz-seferleri", "Ege-Akdeniz Hattı Yeni Sefer Duyurusu", "İzmir-Mersin-Adana hattında haftada üç gün düzenli parsiyel sefer.",
            "Hat duyurusu", "Company", "AllContacts", TopicServices, [SegSouth], [],
            [
                ("İzmir-Mersin-Adana hattında haftada üç düzenli sefer",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nOcak ayından itibaren İzmir-Mersin-Adana hattında pazartesi, çarşamba ve cuma günleri düzenli parsiyel seferlerimiz başlıyor. Bir paletten başlayan yükleriniz için 48 saatte teslim taahhüdü veriyoruz."
                    + "\n\nSefer takvimi: https://acmelojistik.example/ege-akdeniz" + Signature),
            ],
            RunStage.Paused, 0, 30, Budget: 18000m, ActualCost: 2400m),
        new("e-ticaret-depolama", "E-Ticaret Depolama ve Sipariş Hazırlama Paketi", "Dudullu deposunda raf kiralama, toplama-paketleme ve aynı gün kargo teslimi paketi.",
            "Yeni hizmet tanıtımı", "Company", "PrimaryContact", TopicServices, [],
            [(DemoMasterData.AnadoluElektronik, true, "E-ticaret hacmi büyüyor"), (DemoMasterData.EgeTekstil, true, "Online mağaza açtı"), (DemoMasterData.KuzeyMobilya, true, "Eski müşteri; geri kazanım")],
            [
                ("E-ticaret siparişleriniz için depolama ve paketleme tek pakette",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nDudullu depomuzda raf kiralama, sipariş toplama-paketleme ve 14:00'e kadar gelen siparişlerde aynı gün kargoya teslim hizmetini tek pakette sunuyoruz. Fiyatlandırma sipariş adedine göre kademelidir."
                    + "\n\nPaket ayrıntıları: https://acmelojistik.example/e-ticaret" + Signature),
            ],
            RunStage.Cancelled, -1, 30, Budget: 15000m, ActualCost: 1200m),
        new("antrepo-stok-finansmani", "Antrepoda Stok Finansmanı Bilgilendirmesi", "Antrepodaki mallar için anlaşmalı bankalarla sunulan stok finansmanı.",
            "Çapraz satış", "Company", "PrimaryContact", TopicCampaigns, [SegMarmara], [],
            [
                ("Antrepodaki stoklarınız teminat olabilir",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nAntrepomuzda bekleyen mallarınızı anlaşmalı bankalarımız aracılığıyla teminat göstererek işletme kredisi kullanabilirsiniz." + Signature),
            ],
            RunStage.Rejected, 7, 30),
        new("bahar-ihracat", "Bahar Dönemi İhracat Kapasite Rezervasyonu", "Mart-Mayıs ihracat sezonu için erken kapasite rezervasyonu çağrısı.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [SegSouth],
            [(DemoMasterData.EgeTekstil, true, "İhracatçı; öncelikli")],
            [
                ("Bahar ihracat sezonu için kapasitenizi şimdiden ayırın",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nMart-Mayıs döneminde Avrupa hattındaki araç kapasitemizin bir bölümünü erken rezervasyon yapan müşterilerimize ayırıyoruz. 15 Şubat'a kadar bildirilen haftalık hacimlerde fiyat sabitlenir." + Signature),
            ],
            RunStage.Draft, 45, 75, Budget: 25000m, TestSend: false),
        new(WelcomeCampaign, "Yeni Müşteri Karşılama Serisi", "Karşılama yolculuğunun kullandığı ileti içerikleri.",
            "Müşteri deneyimi", "Company", "PrimaryContact", TopicServices, [], [],
            [
                ("Acme Lojistik'e hoş geldiniz",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n{{firma|Firmanız}} ile çalışmaya başladığımız için teşekkür ederiz. Sevkiyatlarınızı müşteri portalından takip edebilir, destek taleplerinizi destek@acmelojistik.example adresine iletebilirsiniz. Müşteri temsilciniz Elif Şahin'e 0216 555 00 40 numarasından ulaşabilirsiniz."
                    + "\n\nPortal: https://acmelojistik.example/portal" + Signature),
                ("Sizin için başka neler yapabiliriz?",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nKara taşımacılığının yanında gümrüklü antrepo, soğuk zincir, e-ticaret depolama ve gümrük müşavirliği koordinasyonu hizmetlerimizle tedarik zincirinizin tamamında yanınızdayız."
                    + "\n\nHizmetlerimiz: https://acmelojistik.example/hizmetler" + Signature),
            ],
            RunStage.None, -30, 365, TestSend: false),
        new("yaz-2025-depolama", "2025 Yaz Dönemi Depolama Kampanyası", "Geçen yılın sezonluk depolama kampanyası (arşiv).",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [], [],
            [
                ("Yaz döneminde depolama alanınızı garantiye alın",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nHaziran-Ağustos döneminde üç ay ve üzeri depolama sözleşmelerinde palet başı fiyat sabitlenir." + Signature),
            ],
            RunStage.None, -180, 90, Budget: 20000m, ActualCost: 19400m, TestSend: false, Archive: true),
    ];

    /// <summary>Kampanya yanıtı: tür, not, yanıtı işleyen üye, uygulanan eylemler (take, convert-to-lead, create-activity, apply-opt-out, close).</summary>
    private sealed record ResponseSpec(string Kind, string Note, string Owner, string[] Actions, string? CloseReason = null);

    private static readonly (string Campaign, ResponseSpec[] Specs)[] Responses =
    [
        ("antrepo-acilis",
        [
            new("Interested", "Mart ayında gelecek 600 paletlik ithal hammadde için antrepo fiyatı istiyorlar.", "can", ["take", "convert-to-lead", "create-activity"]),
            new("MeetingRequest", "Tesisi görmek için önümüzdeki hafta ziyaret planlamak istiyorlar.", "can", ["take", "create-activity"]),
            new("Question", "Antrepoda ADR'li ürün kabul ediliyor mu diye sordular.", "elif", ["take", "close"], "ADR sınıf 3 ve 8 kabul edildiği bilgisi verildi."),
            new("NotInterested", "Kendi depoları yeterli; şu an ihtiyaç yok.", "can", ["close"], "İhtiyaç yok; altı ay sonra yeniden aranacak."),
            new("OptOut", "Bu tür duyuruları almak istemediklerini yazdılar.", "elif", ["apply-opt-out"]),
            new("Other", "İleti lojistik müdürüne iletilmiş, o dönüş yapacak.", "can", []),
        ]),
        ("soguk-zincir",
        [
            new("Interested", "Hasat döneminde haftada 4 frigorifik araç ihtiyacı var; hat bazlı teklif bekliyorlar.", "can", ["take", "convert-to-lead"]),
            new("Question", "Sıcaklık kayıt raporunun hangi aralıkla ölçüm aldığını sordular.", "elif", ["take"]),
            new("Complaint", "Aynı duyurunun iki kişiye birden gitmesinden rahatsız olmuşlar.", "elif", ["take", "close"], "Özür dilendi; firmanın tek irtibat kişisi işaretlendi."),
        ]),
    ];

    private enum JourneyState
    {
        Draft,
        Published,
        Paused,
    }

    private sealed record JourneySpec(string Code, string Name, string Description, string Segment, string Reentry, JourneyState State);

    private const string WelcomeJourney = "yeni-musteri-karsilama";

    private static readonly JourneySpec[] Journeys =
    [
        new(WelcomeJourney, "Yeni müşteri karşılama", "Marmara bölgesindeki firmalara hoş geldiniz iletisi, ardından hizmet tanıtımı.", SegMarmara, "Never", JourneyState.Published),
        new("soguk-zincir-besleme", "Soğuk zincir ilgi besleme", "Soğuk zincir adaylarına aralıklı bilgilendirme; sezon başlayana kadar duraklatıldı.", SegCold, "AfterExit", JourneyState.Paused),
        new("ege-akdeniz-tanitim", "Ege-Akdeniz hattı tanıtım serisi", "Yeni hat için üç adımlı tanıtım; içerikler hazırlanıyor.", SegSouth, "Never", JourneyState.Draft),
    ];
}
