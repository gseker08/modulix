using System.Text.Json.Nodes;
using static Modulix.Api.Development.Demo.BoyssDemoData;

namespace Modulix.Api.Development.Demo;

// Boyss Petrokimya'nın pazarlama örnek verisi: segmentler, kampanyalar (her aşamadan), yanıtlar ve yolculuklar. Hedef kitle Boyss'un CRM
// firmaları ve kişileridir; e-posta metinleri bir kimyasal hammadde dağıtıcısının gönderebileceği duyurulardır. Hazırlayan satış müdürü
// (baris, "can" anahtarıyla), onaylayan ve gönderen genel müdürdür (kerem, "ayse" anahtarıyla).
public sealed partial class MarketingDemoPart
{
    private const string BoyssDeniedAddress = "ferhat.kilinc@akdeniztaban.demo";
    private const string BoyssSurveyOptOutAddress = "levent.aydemir@guneykimya.demo";

    private const string BoyssSignature = "\n\nSaygılarımızla,\nBarış Uçar\nBoyss Petrokimya Satış Ekibi\n0216 555 70 70 · satis@boysspetrokimya.example";

    private const string BoyssSegPolimer = "polimer-kaucuk-musterileri";
    private const string BoyssSegPigment = "pigment-katki-musterileri";
    private const string BoyssSegAnadolu = "anadolu-akdeniz-hatti";

    private static readonly SegmentSpec[] BoyssSegments =
    [
        new(SegAll, "İrtibat kişisi olan firmalar", "En az bir irtibat kişisi tanımlı bütün firmalar; genel duyuruların tabanı. Tedarikçi ve hizmet sağlayıcılar hariçtir.", "Company",
            "Genel duyurular", Leaf("crm.company.contacts", "exists"), SegmentState.Published,
            [
                (TuzlaAntrepo, false, "Hizmet sağlayıcı; müşteri duyurularına dahil edilmez"), (KuzeyGumruk, false, "Hizmet sağlayıcı; müşteri duyurularına dahil edilmez"),
                (DorukAdr, false, "Taşıyıcı; müşteri duyurularına dahil edilmez"), (LimanSolvent, false, "Tedarikçi; müşteri duyurularına dahil edilmez"),
            ]),
        new(SegMarmara, "Marmara bölgesi firmaları", "İstanbul, Kocaeli ve Tekirdağ'daki firmalar; Tuzla ve Çayırova depolarına yakın müşteriler.", "Company", "Bölgesel kampanyalar",
            Or(City("İstanbul"), City("Kocaeli"), City("Tekirdağ")), SegmentState.Published, [],
            Revision: Or(City("İstanbul"), City("Kocaeli"), City("Tekirdağ"), City("Bursa"))),
        new(BoyssSegPolimer, "Polimer ve kauçuk müşterileri", "Satış ekibinin elle seçtiği, poliolefin, PVC ve sentetik kauçuk alan kablo, profil ve otomotiv firmaları.", "Company", "Polimer fiyat duyuruları",
            null, SegmentState.Published,
            [
                (MarmaraKablo, true, "XLPE ve HFFR kablo compoundları"), (EgeProfil, true, "PVC pencere profili"), (AnadoluKaucuk, true, "EPDM ve peroksit kür sistemi"),
                (BursaOtomotivPlastik, true, "PP kopolimer ve ABS"), (CukurovaAmbalaj, true, "Film sınıfı LLDPE"),
            ]),
        new(BoyssSegPigment, "Pigment ve katkı müşterileri", "TiO2, karbon siyahı, stabilizatör ve kaydırıcı katkı alan firmalar.", "Company", "Katkı ve pigment duyuruları",
            null, SegmentState.Published,
            [
                (KorfezMasterbatch, true, "Beyaz ve siyah masterbatch"), (EgeProfil, true, "Stabilizatör ve TiO2"), (TrakyaBoya, true, "Pigment ve kurutucu"),
                (CukurovaAmbalaj, true, "Kaydırıcı katkı"),
            ]),
        new(BoyssSegAnadolu, "Anadolu ve Akdeniz hattı", "Konya, Ankara, Kayseri, Gaziantep, Adana ve Mersin'deki firmalar.", "Company", "Hat duyuruları",
            Or(City("Konya"), City("Ankara"), City("Kayseri"), City("Gaziantep"), City("Adana"), City("Mersin")), SegmentState.Published, []),
        new(SegDeciders, "Karar vericiler", "Yıllık anlaşma ve fiyat görüşmelerini yürüten yöneticiler.", "Person", "Anket ve üst düzey iletişim",
            null, SegmentState.Published,
            [
                ("serdar.akin@marmarakablo.demo", true, "Satın alma müdürü"), ("hakan.turkmen@egeprofil.demo", true, "Fabrika müdürü"),
                ("mustafa.karatas@anadolukaucuk.demo", true, "Teknik müdür"), ("engin.bozkurt@bursaotoplastik.demo", true, "Tedarik zinciri müdürü"),
                ("okan.cetin@cukurovaambalaj.demo", true, "Satın alma uzmanı"), ("gokhan.ersoy@korfezmasterbatch.demo", true, "Satın alma müdürü"),
            ]),
        new("yapi-kimyasallari-adaylari", "Yapı kimyasalları adayları", "Mastik ve yapıştırıcı üreticisi adaylar; silan ve katalizör kampanyası açılınca kullanılacak.", "Company", "Aday kazanımı",
            Or(City("Ankara"), City("Kayseri")), SegmentState.Draft, []),
        new("plasteurasia-2025-ziyaretcileri", "PlastEurasia 2025 fuar ziyaretçileri", "2025 fuarında standı ziyaret eden firmalar (eski liste).", "Company", "Fuar takibi",
            null, SegmentState.Archived,
            [(BaskentYapiKimya, true, "Stant ziyareti; silan sordu"), (IcAnadoluHortum, true, "Stant ziyareti; DOTP sordu")]),
    ];

    private static readonly CampaignSpec[] BoyssCampaigns =
    [
        new("polimer-fiyat-2027", "2027 Polimer Fiyat ve Yıllık Anlaşma Duyurusu", "2027 yıllık anlaşma dönemi için LLDPE, PP ve EPDM fiyat endeksi ve tonaj indirimi bilgilendirmesi.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [BoyssSegPolimer],
            [(EgeProfil, false, "Yıllık anlaşma görüşmesi ayrıca yürütülüyor")],
            [
                ("2027 yıllık polimer anlaşmaları için fiyat endeksimiz hazır",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n2027 yılı için LLDPE, PP ve EPDM fiyatlarını aylık endekse bağlayan yıllık anlaşma modelimizi hazırladık. {{firma|Firmanız}} için 100 tonun üzerindeki aylık çekişlerde kademeli tonaj indirimi uygulanıyor."
                    + "\n\nTuzla deposunda emniyet stoğu ayırmak ve fiyat formülünü görüşmek için bu iletiyi yanıtlamanız yeterli.\n\nAyrıntılar: https://boysspetrokimya.example/yillik-anlasma" + BoyssSignature),
                ("2027 yıllık anlaşma: tonaj indirimi ve emniyet stoğu seçenekleri",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n2027 yıllık anlaşma modelimizde aylık 25 tona kadar %1,5, 100 tona kadar %3 ve üzerinde %4,5 tonaj indirimi uyguluyoruz. Tuzla'daki depomuzda {{firma|firmanız}} adına 100 tona kadar emniyet stoğu ayırabiliriz."
                    + "\n\n31 Aralık'a kadar imzalanan anlaşmalarda ilk çeyrek fiyatı sabitlenir.\n\nAyrıntılar: https://boysspetrokimya.example/yillik-anlasma" + BoyssSignature),
            ],
            RunStage.Completed, -6, 45, Budget: 40000m, ActualCost: 31200m),
        new("peroksit-teknik-gun", "Organik Peroksit ve Kür Sistemi Teknik Günü", "Dikümil peroksit ve kür sistemi seçimi üzerine müşteri teknik semineri daveti.",
            "Teknik etkinlik", "Company", "AllContacts", TopicServices, [BoyssSegPolimer],
            [(BursaOtomotivPlastik, true, "Ar-Ge ekibi katılmak istedi")],
            [
                ("Peroksit ve kür sistemi teknik günümüze davetlisiniz",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nÜreticimizin teknik ekibiyle birlikte XLPE kablo, EPDM ve kauçuk hamurlarında peroksit seçimi, depolama ve güvenli kullanım konularını ele alacağımız teknik günümüze {{firma|firmanızı}} davet ediyoruz."
                    + "\n\nKatılım ücretsizdir; kontenjan sınırlıdır. Kaydınız için bu iletiyi yanıtlayabilirsiniz.\n\nProgram: https://boysspetrokimya.example/teknik-gun" + BoyssSignature),
            ],
            RunStage.CompletedByJob, -2, 30, Budget: 25000m, ActualCost: 9800m),
        new("tio2-fiyat-uyarisi", "TiO2 ve Karbon Siyahı Fiyat Güncellemesi", "Pigment fiyatlarındaki ham madde kaynaklı artışın ve ön alım fırsatının duyurusu.",
            "Fiyat duyurusu", "Company", "PrimaryContact", TopicCampaigns, [BoyssSegPigment], [],
            [
                ("Pigment fiyatlarında artış öncesi ön alım fırsatı",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nRutil TiO2 ve N330 karbon siyahında üreticilerden gelen fiyat artışı bildirimi nedeniyle ocak ayı fiyatlarında yükseliş bekliyoruz. {{firma|Firmanız}} için aralık sonuna kadar verilecek siparişleri mevcut fiyatla kabul ediyoruz."
                    + "\n\nStoklarımız Tuzla ve Çayırova depolarındadır; sevkiyat 3 iş günü içindedir.\n\nFiyat listesi: https://boysspetrokimya.example/fiyat-listesi" + BoyssSignature),
            ],
            RunStage.Completed, -4, 21, Budget: 15000m, ActualCost: 8400m),
        new("pvc-kursunsuz-gecis", "PVC Kurşunsuz Stabilizatöre Geçiş Kampanyası", "Kalsiyum-çinko tek paket stabilizatör deneme partisi ve teknik destek paketi.",
            "Yeni ürün tanıtımı", "Company", "PrimaryContact", TopicServices, [BoyssSegPigment], [],
            [
                ("Kurşunsuz stabilizatöre geçişte ücretsiz deneme partisi",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nPVC profil ve boru üretiminde kurşunsuz kalsiyum-çinko tek paket stabilizatöre geçmek isteyen müşterilerimize 500 kg ücretsiz deneme partisi ve yerinde reçete desteği sunuyoruz."
                    + "\n\nTeknik bilgi formu: https://boysspetrokimya.example/ca-zn-stabilizator" + BoyssSignature),
            ],
            RunStage.Scheduled, 3, 40, Budget: 35000m),
        new("memnuniyet-2026", "2026 Müşteri Memnuniyeti Anketi", "Yıllık hizmet ve ürün kalitesi anketi; sonuçlar 2027 tedarik planına girdi olacak.",
            "Müşteri deneyimi", "Person", "PrimaryContact", TopicSurveys, [SegDeciders], [],
            [
                ("Hizmetimizi 3 dakikada değerlendirir misiniz?",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n2026 yılında {{firma|firmanız}} ile yaptığımız çalışmaları sizin gözünüzden değerlendirmek istiyoruz. Ürün kalitesi, teslimat ve teknik destek üzerine sekiz soruluk anketimiz yaklaşık üç dakika sürüyor."
                    + "\n\nAnket: https://boysspetrokimya.example/anket-2026\n\nGörüşleriniz için teşekkür ederiz.\n\nSaygılarımızla,\nKerem Aydoğan\nGenel Müdür, Boyss Petrokimya"),
            ],
            RunStage.PendingApproval, 5, 21),
        new("alev-geciktirici-hffr", "Halojensiz Kablo İçin Alev Geciktirici Tanıtımı", "ATH ve MDH ile HFFR kablo compound reçeteleri; kablo üreticilerine teknik tanıtım.",
            "Yeni ürün tanıtımı", "Company", "AllContacts", TopicServices, [BoyssSegPolimer], [],
            [
                ("HFFR kablo compoundunuz için ATH ve MDH çözümleri",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nHalojensiz alev geciktirici kablo compoundlarında yüzey işlemli ATH ve MDH kalitelerimizi, vinil silan ve proses yardımcılarıyla birlikte öneriyoruz. {{firma|Firmanız}} için reçete bazlı numune ve teknik destek hazırlayabiliriz."
                    + "\n\nÜrün bilgileri: https://boysspetrokimya.example/alev-geciktiriciler" + BoyssSignature),
            ],
            RunStage.Paused, 0, 30, Budget: 20000m, ActualCost: 3100m),
        new("bayi-kis-kampanyasi", "Bayi Kış Dönemi Stok Kampanyası", "Anadolu ve Akdeniz bayilerine kış öncesi stok alımlarında ek iskonto.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [BoyssSegAnadolu],
            [(GuneyKimya, true, "Bölge bayisi; öncelikli")],
            [
                ("Kış stoklarınız için bayi iskontosunu artırdık",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nKış öncesi stok alımlarınızda bayi fiyat listemize ek %2 iskonto tanımladık. {{firma|Firmanız}} için sevkiyatı Çayırova antrepodan haftalık planlayabiliriz." + BoyssSignature),
            ],
            RunStage.Cancelled, -1, 30, Budget: 12000m, ActualCost: 1500m),
        new("yil-sonu-solvent", "Yıl Sonu Solvent ve Kurutucu Kampanyası", "MEK, etil asetat ve kobalt kurutucuda yıl sonu IBC indirimi.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [SegMarmara], [],
            [
                ("Solvent alımlarınızda yıl sonu IBC indirimi",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nMEK ve etil asetatta 20 tonun üzerindeki IBC siparişlerinde kilogram başına indirim uygulanacaktır." + BoyssSignature),
            ],
            RunStage.Rejected, 7, 30),
        new("bahar-masterbatch", "Bahar Dönemi Masterbatch Hammadde Rezervasyonu", "Mart-Mayıs sezonu için TiO2, karbon siyahı ve PE wax erken rezervasyon çağrısı.",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [BoyssSegPigment],
            [(KorfezMasterbatch, true, "Masterbatch üreticisi; öncelikli")],
            [
                ("Bahar sezonu için pigment kapasitenizi şimdiden ayırın",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nMart-Mayıs döneminde pigment ve katkı talebindeki artışa karşı stoklarımızın bir bölümünü erken rezervasyon yapan müşterilerimize ayırıyoruz. 15 Şubat'a kadar bildirilen aylık hacimlerde fiyat sabitlenir." + BoyssSignature),
            ],
            RunStage.Draft, 45, 75, Budget: 22000m, TestSend: false),
        new("kaucuk-stok-rezervasyonu", "Sentetik Kauçuk Stok Rezervasyonu", "SBR, EPDM ve SBS için ithalat partisi öncesi ön rezervasyon çağrısı.",
            "Çapraz satış", "Company", "PrimaryContact", TopicCampaigns, [], 
            [(AnadoluKaucuk, true, "EPDM ana müşterisi"), (AkdenizTaban, true, "SBS için eski müşteri; geri kazanım")],
            [
                ("Ocak ithalat partisi için kauçuk rezervasyonlarınızı alıyoruz",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nOcak sonunda limana gelecek SBR 1502, EPDM ve SBS partisi için ön rezervasyon alıyoruz. Rezervasyon yapan müşterilerimize ilk sevkiyatta öncelik tanınır." + BoyssSignature),
            ],
            RunStage.Draft, 30, 45, TestSend: false),
        new(WelcomeCampaign, "Yeni Müşteri Karşılama Serisi", "Karşılama yolculuğunun kullandığı ileti içerikleri.",
            "Müşteri deneyimi", "Company", "PrimaryContact", TopicServices, [], [],
            [
                ("Boyss Petrokimya'ya hoş geldiniz",
                    "Sayın {{ad_soyad|müşterimiz}},\n\n{{firma|Firmanız}} ile çalışmaya başladığımız için teşekkür ederiz. Sipariş ve sevkiyat sorularınız için satis@boysspetrokimya.example adresine yazabilir, teknik bilgi ve güvenlik bilgi formlarına web sitemizden ulaşabilirsiniz."
                    + "\n\nÜrünlerimiz: https://boysspetrokimya.example/urunler" + BoyssSignature),
                ("Sizin için başka neler yapabiliriz?",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nPolimerlerin yanında kauçuk, peroksit, alev geciktirici, stabilizatör ve katkı gruplarında tek noktadan tedarik sağlıyoruz. Tuzla ve Çayırova depolarımızdan haftalık parsiyel sevkiyat yapabiliriz."
                    + "\n\nÜrün grupları: https://boysspetrokimya.example/urun-gruplari" + BoyssSignature),
            ],
            RunStage.None, -30, 365, TestSend: false),
        new("yaz-2025-pigment", "2025 Yaz Dönemi Pigment Kampanyası", "Geçen yılın sezonluk pigment kampanyası (arşiv).",
            "Dönemsel satış kampanyası", "Company", "PrimaryContact", TopicCampaigns, [], [],
            [
                ("Yaz döneminde pigment fiyatını sabitleyin",
                    "Sayın {{ad_soyad|müşterimiz}},\n\nHaziran-Ağustos döneminde üç ay boyunca aylık 10 tonun üzerindeki pigment alımlarında fiyat sabitlenir." + BoyssSignature),
            ],
            RunStage.None, -180, 90, Budget: 18000m, ActualCost: 17200m, TestSend: false, Archive: true),
    ];

    private static readonly (string Campaign, ResponseSpec[] Specs)[] BoyssResponses =
    [
        ("polimer-fiyat-2027",
        [
            new("Interested", "2027 yıllık LLDPE anlaşması için fiyat formülünü görüşmek istiyorlar.", "can", ["take", "convert-to-lead", "create-activity"]),
            new("MeetingRequest", "Tonaj indirimi ve emniyet stoğu için toplantı talep ettiler.", "can", ["take", "create-activity"]),
            new("Question", "Fiyat endeksinin hangi kaynağa bağlı olduğunu sordular.", "elif", ["take", "close"], "Endeks kaynağı ve aylık güncelleme günü bilgisi verildi."),
            new("NotInterested", "Yıllık anlaşmayı ikinci yarıda değerlendirecekler.", "can", ["close"], "İhtiyaç yok; Haziran'da yeniden aranacak."),
            new("OptOut", "Bu tür duyuruları almak istemediklerini yazdılar.", "elif", ["apply-opt-out"]),
        ]),
        ("peroksit-teknik-gun",
        [
            new("Interested", "Teknik güne iki mühendisle katılmak istiyorlar; kablo hattı için peroksit teklifi de istediler.", "can", ["take", "convert-to-lead"]),
            new("Question", "Peroksit depolama sıcaklığı ve raf ömrünü sordular.", "elif", ["take"]),
            new("Complaint", "Aynı davetin iki kişiye birden gitmesinden rahatsız olmuşlar.", "elif", ["take", "close"], "Özür dilendi; firmanın tek irtibat kişisi işaretlendi."),
        ]),
        ("tio2-fiyat-uyarisi",
        [
            new("Interested", "Aralık sonuna kadar 40 ton TiO2 ön alım yapmak istiyorlar.", "can", ["take", "create-activity"]),
            new("Other", "İleti satın alma müdürüne iletilmiş, o dönüş yapacak.", "can", []),
        ]),
    ];

    private static readonly JourneySpec[] BoyssJourneys =
    [
        new(WelcomeJourney, "Yeni müşteri karşılama", "Marmara bölgesindeki firmalara hoş geldiniz iletisi, ardından ürün grupları tanıtımı.", SegMarmara, "Never", JourneyState.Published),
        new("peroksit-besleme", "Peroksit ve kür sistemi ilgi besleme", "Polimer ve kauçuk müşterilerine aralıklı teknik bilgilendirme; teknik gün sonrasına kadar duraklatıldı.", BoyssSegPolimer, "AfterExit", JourneyState.Paused),
        new("pigment-tanitim", "Pigment ve katkı tanıtım serisi", "Yeni pigment kaliteleri için üç adımlı tanıtım; içerikler hazırlanıyor.", BoyssSegPigment, "Never", JourneyState.Draft),
    ];
}
